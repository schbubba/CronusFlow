using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using StoryForge.Data;

namespace StoryForge.Organization.Data;

internal sealed class OrganizationGovernanceRepository : IOrganizationGovernanceRepository
{
    private readonly OrganizationDbContext _context;
    private readonly TrustedDataScopeSource _trustedScopes;

    public OrganizationGovernanceRepository(
        OrganizationDbContext context,
        TrustedDataScopeSource? trustedScopes = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _trustedScopes = trustedScopes ?? OrganizationModuleDatabase.CreateHostTrustedScopeSource();
    }

    public async Task<ResponsibilityDefinitionRecord> CreateResponsibilityAsync(
        ResponsibilityDefinitionRecord record,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(record.OrganizationId);
        var entity = new ResponsibilityDefinitionEntity
        {
            ResponsibilityId = record.ResponsibilityId,
            OrganizationId = record.OrganizationId,
            Code = record.Code,
            Title = record.Title,
            Description = record.Description,
            Category = record.Category,
            Status = record.Status,
            SourceTemplateVersionId = record.SourceTemplateVersionId,
            SourceTemplateElementKey = record.SourceTemplateElementKey,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            RowVersion = record.RowVersion,
        };
        _context.Responsibilities.Add(entity);
        await SaveAsync(
                cancellationToken,
                "A responsibility definition with this code already exists.",
                GovernanceErrorCodes.AlreadyExists)
            .ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<ResponsibilityDefinitionRecord?> GetResponsibilityAsync(
        string organizationId,
        string responsibilityId,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var entity = await _context.Responsibilities
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.ResponsibilityId == responsibilityId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<ResponsibilityDefinitionRecord>> ListResponsibilitiesAsync(
        string organizationId,
        bool includeArchived,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var query = _context.Responsibilities
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (!includeArchived)
        {
            query = query.Where(item => item.Status != GovernanceStatuses.Archived);
        }

        return await query
            .OrderBy(item => item.Code)
            .ThenBy(item => item.ResponsibilityId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<ResponsibilityDefinitionRecord?> ArchiveResponsibilityAsync(
        string organizationId,
        string responsibilityId,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var entity = await _context.Responsibilities
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.ResponsibilityId == responsibilityId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "responsibility");
        entity.Status = GovernanceStatuses.Archived;
        entity.UpdatedAt = updatedAt;
        entity.RowVersion = checked(expectedRowVersion + 1);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<OrganizationalRoleRecord> CreateRoleAsync(
        OrganizationalRoleRecord record,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(record.OrganizationId);
        var entity = new OrganizationalRoleEntity
        {
            OrgRoleId = record.OrgRoleId,
            OrganizationId = record.OrganizationId,
            Code = record.Code,
            Name = record.Name,
            Description = record.Description,
            ScopeKind = record.ScopeKind,
            Status = record.Status,
            SourceTemplateVersionId = record.SourceTemplateVersionId,
            SourceTemplateElementKey = record.SourceTemplateElementKey,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            RowVersion = record.RowVersion,
        };
        _context.Roles.Add(entity);
        await SaveAsync(
                cancellationToken,
                "An organizational role with this code already exists.",
                GovernanceErrorCodes.AlreadyExists)
            .ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<OrganizationalRoleRecord?> GetRoleAsync(
        string organizationId,
        string orgRoleId,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var entity = await _context.Roles
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.OrgRoleId == orgRoleId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<OrganizationalRoleRecord>> ListRolesAsync(
        string organizationId,
        bool includeArchived,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var query = _context.Roles
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (!includeArchived)
        {
            query = query.Where(item => item.Status != GovernanceStatuses.Archived);
        }

        return await query
            .OrderBy(item => item.Code)
            .ThenBy(item => item.OrgRoleId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<OrganizationalRoleRecord?> ArchiveRoleAsync(
        string organizationId,
        string orgRoleId,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var entity = await _context.Roles
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.OrgRoleId == orgRoleId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "organizational role");
        entity.Status = GovernanceStatuses.Archived;
        entity.UpdatedAt = updatedAt;
        entity.RowVersion = checked(expectedRowVersion + 1);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<ApprovalAuthorityRecord> CreateAuthorityAsync(
        ApprovalAuthorityRecord record,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(record.OrganizationId);
        var entity = new ApprovalAuthorityEntity
        {
            AuthorityId = record.AuthorityId,
            OrganizationId = record.OrganizationId,
            AuthorityCode = record.AuthorityCode,
            Title = record.Title,
            Description = record.Description,
            ActionScope = record.ActionScope,
            RequiresHuman = record.RequiresHuman,
            IncludeAncestorUnitScopes = record.IncludeAncestorUnitScopes,
            Status = record.Status,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            RowVersion = record.RowVersion,
        };
        _context.Authorities.Add(entity);
        await SaveAsync(
                cancellationToken,
                "An approval authority with this code already exists.",
                GovernanceErrorCodes.AlreadyExists)
            .ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<ApprovalAuthorityRecord?> GetAuthorityAsync(
        string organizationId,
        string authorityId,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var entity = await _context.Authorities
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.AuthorityId == authorityId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<ApprovalAuthorityRecord?> GetAuthorityByCodeAsync(
        string organizationId,
        string authorityCode,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var entity = await _context.Authorities
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.AuthorityCode == authorityCode,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<ApprovalAuthorityRecord>> ListAuthoritiesAsync(
        string organizationId,
        bool includeArchived,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var query = _context.Authorities
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (!includeArchived)
        {
            query = query.Where(item => item.Status != GovernanceStatuses.Archived);
        }

        return await query
            .OrderBy(item => item.AuthorityCode)
            .ThenBy(item => item.AuthorityId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<ApprovalAuthorityRecord?> ArchiveAuthorityAsync(
        string organizationId,
        string authorityId,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var entity = await _context.Authorities
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.AuthorityId == authorityId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "approval authority");
        entity.Status = GovernanceStatuses.Archived;
        entity.UpdatedAt = updatedAt;
        entity.RowVersion = checked(expectedRowVersion + 1);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<IReadOnlyList<RoleAuthorityRecord>> ReplaceRoleAuthoritiesAsync(
        string organizationId,
        string orgRoleId,
        IReadOnlyList<RoleAuthorityRecord> records,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        return await InTransactionAsync(async () =>
        {
            var existing = await _context.RoleAuthorities
                .Where(item => item.OrganizationId == organizationId
                    && item.OrgRoleId == orgRoleId)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            _context.RoleAuthorities.RemoveRange(existing);
            var entities = records.Select(record => new OrganizationalRoleAuthorityEntity
            {
                OrgRoleId = record.OrgRoleId,
                AuthorityId = record.AuthorityId,
                OrganizationId = record.OrganizationId,
                ConstraintJson = record.ConstraintJson,
                CreatedAt = record.CreatedAt,
            }).ToArray();
            _context.RoleAuthorities.AddRange(entities);
            await SaveAsync(cancellationToken).ConfigureAwait(false);
            return entities
                .OrderBy(item => item.AuthorityId, StringComparer.Ordinal)
                .Select(ToRecord)
                .ToArray();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<RoleAuthorityRecord>> ListRoleAuthoritiesAsync(
        string organizationId,
        string orgRoleId,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        return await _context.RoleAuthorities
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.OrgRoleId == orgRoleId)
            .OrderBy(item => item.AuthorityId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<RoleResponsibilityRecord>> ReplaceRoleResponsibilitiesAsync(
        string organizationId,
        string orgRoleId,
        IReadOnlyList<RoleResponsibilityRecord> records,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        return await InTransactionAsync(async () =>
        {
            var existing = await _context.RoleResponsibilities
                .Where(item => item.OrganizationId == organizationId
                    && item.OrgRoleId == orgRoleId)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            _context.RoleResponsibilities.RemoveRange(existing);
            var entities = records.Select(record => new OrganizationalRoleResponsibilityEntity
            {
                OrgRoleId = record.OrgRoleId,
                ResponsibilityId = record.ResponsibilityId,
                OrganizationId = record.OrganizationId,
                CreatedAt = record.CreatedAt,
            }).ToArray();
            _context.RoleResponsibilities.AddRange(entities);
            await SaveAsync(cancellationToken).ConfigureAwait(false);
            return entities
                .OrderBy(item => item.ResponsibilityId, StringComparer.Ordinal)
                .Select(ToRecord)
                .ToArray();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<RoleResponsibilityRecord>> ListRoleResponsibilitiesAsync(
        string organizationId,
        string orgRoleId,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        return await _context.RoleResponsibilities
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.OrgRoleId == orgRoleId)
            .OrderBy(item => item.ResponsibilityId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<OrganizationalRoleAssignmentRecord> CreateRoleAssignmentAsync(
        OrganizationalRoleAssignmentRecord record,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(record.OrganizationId);
        var entity = new OrganizationalRoleAssignmentEntity
        {
            AssignmentId = record.AssignmentId,
            OrganizationId = record.OrganizationId,
            OrgRoleId = record.OrgRoleId,
            HolderKind = record.HolderKind,
            HumanMemberId = record.HumanMemberId,
            AgentId = record.AgentId,
            ScopeKind = record.ScopeKind,
            ScopeUnitId = record.ScopeUnitId,
            EffectiveFrom = record.EffectiveFrom,
            EffectiveTo = record.EffectiveTo,
            Status = record.Status,
            AssignedByPrincipalId = record.AssignedByPrincipalId,
            Notes = record.Notes,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            RowVersion = record.RowVersion,
        };
        _context.RoleAssignments.Add(entity);
        await SaveAsync(
                cancellationToken,
                "An identical active role assignment already exists.",
                GovernanceErrorCodes.RoleAssignmentDuplicate)
            .ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<OrganizationalRoleAssignmentRecord?> GetRoleAssignmentAsync(
        string organizationId,
        string assignmentId,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var entity = await _context.RoleAssignments
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.AssignmentId == assignmentId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<OrganizationalRoleAssignmentRecord?> EndRoleAssignmentAsync(
        string organizationId,
        string assignmentId,
        DateOnly effectiveTo,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var entity = await _context.RoleAssignments
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.AssignmentId == assignmentId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "role assignment");
        entity.EffectiveTo = effectiveTo;
        entity.Status = RoleAssignmentStatuses.Ended;
        entity.UpdatedAt = updatedAt;
        entity.RowVersion = checked(expectedRowVersion + 1);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<IReadOnlyList<OrganizationalRoleAssignmentRecord>> ListRoleAssignmentsAsync(
        string organizationId,
        string? orgRoleId,
        string? holderKind,
        string? holderId,
        bool includeEnded,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var query = _context.RoleAssignments
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (!includeEnded)
        {
            query = query.Where(item => item.Status == RoleAssignmentStatuses.Active);
        }

        if (orgRoleId is not null)
        {
            query = query.Where(item => item.OrgRoleId == orgRoleId);
        }

        if (holderKind is not null && holderId is not null)
        {
            query = holderKind == GovernanceHolderKinds.Human
                ? query.Where(item => item.HolderKind == GovernanceHolderKinds.Human
                    && item.HumanMemberId == holderId)
                : query.Where(item => item.HolderKind == GovernanceHolderKinds.Agent
                    && item.AgentId == holderId);
        }

        return await query
            .OrderBy(item => item.CreatedAt)
            .ThenBy(item => item.AssignmentId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<OrganizationalRoleAssignmentRecord>>
        ListEffectiveRoleAssignmentsAsync(
            string organizationId,
            string holderKind,
            string holderId,
            DateOnly date,
            CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var query = _context.RoleAssignments
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.HolderKind == holderKind
                && item.Status != RoleAssignmentStatuses.Superseded
                && item.EffectiveFrom <= date
                && (item.EffectiveTo == null || item.EffectiveTo > date));
        query = holderKind == GovernanceHolderKinds.Human
            ? query.Where(item => item.HumanMemberId == holderId)
            : query.Where(item => item.AgentId == holderId);
        return await query
            .OrderBy(item => item.AssignmentId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> HasActiveRoleAssignmentAsync(
        string organizationId,
        string orgRoleId,
        string holderKind,
        string? humanMemberId,
        string? agentId,
        string scopeKind,
        string? scopeUnitId,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var query = _context.RoleAssignments
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.OrgRoleId == orgRoleId
                && item.HolderKind == holderKind
                && item.Status == RoleAssignmentStatuses.Active
                && item.ScopeKind == scopeKind
                && item.ScopeUnitId == scopeUnitId);
        query = holderKind == GovernanceHolderKinds.Human
            ? query.Where(item => item.HumanMemberId == humanMemberId)
            : query.Where(item => item.AgentId == agentId);
        return await query.AnyAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<ResponsibilityAssignmentRecord> CreateResponsibilityAssignmentAsync(
        ResponsibilityAssignmentRecord record,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(record.OrganizationId);
        var entity = new ResponsibilityAssignmentEntity
        {
            AssignmentId = record.AssignmentId,
            OrganizationId = record.OrganizationId,
            ResponsibilityId = record.ResponsibilityId,
            TargetKind = record.TargetKind,
            OrgRoleId = record.OrgRoleId,
            ScopeUnitId = record.ScopeUnitId,
            PositionId = record.PositionId,
            HumanMemberId = record.HumanMemberId,
            AgentId = record.AgentId,
            EffectiveFrom = record.EffectiveFrom,
            EffectiveTo = record.EffectiveTo,
            Status = record.Status,
            Source = record.Source,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            RowVersion = record.RowVersion,
        };
        _context.ResponsibilityAssignments.Add(entity);
        await SaveAsync(
                cancellationToken,
                "The responsibility assignment already exists.",
                GovernanceErrorCodes.AlreadyExists)
            .ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<ResponsibilityAssignmentRecord?> GetResponsibilityAssignmentAsync(
        string organizationId,
        string assignmentId,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var entity = await _context.ResponsibilityAssignments
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.AssignmentId == assignmentId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<ResponsibilityAssignmentRecord?> EndResponsibilityAssignmentAsync(
        string organizationId,
        string assignmentId,
        DateOnly effectiveTo,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var entity = await _context.ResponsibilityAssignments
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.AssignmentId == assignmentId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "responsibility assignment");
        entity.EffectiveTo = effectiveTo;
        entity.Status = ResponsibilityAssignmentStatuses.Ended;
        entity.UpdatedAt = updatedAt;
        entity.RowVersion = checked(expectedRowVersion + 1);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<IReadOnlyList<ResponsibilityAssignmentRecord>>
        ListResponsibilityAssignmentsAsync(
            string organizationId,
            string? targetKind,
            string? targetId,
            bool includeEnded,
            CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var query = _context.ResponsibilityAssignments
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (!includeEnded)
        {
            query = query.Where(item => item.Status == ResponsibilityAssignmentStatuses.Active);
        }

        if (targetKind is not null)
        {
            query = query.Where(item => item.TargetKind == targetKind);
            if (targetId is not null)
            {
                query = targetKind switch
                {
                    ResponsibilityTargetKinds.OrgRole =>
                        query.Where(item => item.OrgRoleId == targetId),
                    ResponsibilityTargetKinds.Unit =>
                        query.Where(item => item.ScopeUnitId == targetId),
                    ResponsibilityTargetKinds.Position =>
                        query.Where(item => item.PositionId == targetId),
                    ResponsibilityTargetKinds.HumanMember =>
                        query.Where(item => item.HumanMemberId == targetId),
                    ResponsibilityTargetKinds.Agent =>
                        query.Where(item => item.AgentId == targetId),
                    _ => query.Where(_ => false),
                };
            }
        }
        else if (targetId is not null)
        {
            query = query.Where(item =>
                item.OrgRoleId == targetId
                || item.ScopeUnitId == targetId
                || item.PositionId == targetId
                || item.HumanMemberId == targetId
                || item.AgentId == targetId);
        }

        return await query
            .OrderBy(item => item.CreatedAt)
            .ThenBy(item => item.AssignmentId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<string?> GetUnitStatusAsync(
        string organizationId,
        string unitId,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        return await _context.Units
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.UnitId == unitId)
            .Select(item => item.Status)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>?> GetUnitAncestorIdsAsync(
        string organizationId,
        string unitId,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var exists = await _context.Units
            .AsNoTracking()
            .AnyAsync(
                item => item.OrganizationId == organizationId && item.UnitId == unitId,
                cancellationToken)
            .ConfigureAwait(false);
        if (!exists)
        {
            return null;
        }

        return await _context.UnitClosure
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.DescendantUnitId == unitId)
            .OrderBy(item => item.Depth)
            .Select(item => item.AncestorUnitId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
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

    private void RequireOrganizationScope(string organizationId) =>
        DataScopeGuard.ValidateOrganizationScope(_context.ActiveScope, organizationId);

    private static void RequireVersion(int actual, int expected, string entity)
    {
        if (actual != expected)
        {
            throw new OrganizationConflictException(
                $"The {entity} changed since it was read.",
                OrganizationErrorCodes.RowVersionConflict);
        }
    }

    private async Task SaveAsync(
        CancellationToken cancellationToken,
        string? uniqueMessage = null,
        string uniqueCode = OrganizationErrorCodes.Conflict)
    {
        try
        {
            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            // Clear tracked entities after a successful save so a later create with
            // the same unique values reaches the database constraint and maps to a
            // domain conflict instead of an EF change-tracker identity conflict.
            _context.ChangeTracker.Clear();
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
                "The record changed since it was read.",
                OrganizationErrorCodes.RowVersionConflict);
        }
        catch (DbUpdateException exception) when (IsConstraintViolation(exception))
        {
            _context.ChangeTracker.Clear();
            if (exception.InnerException is SqliteException sqlite
                && sqlite.Message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase))
            {
                throw new OrganizationConflictException(
                    uniqueMessage ?? "The record conflicts with an existing record.",
                    uniqueCode);
            }

            throw new OrganizationValidationException(
                "The governance record violates a schema constraint.");
        }
    }

    private static bool IsConstraintViolation(DbUpdateException exception) =>
        exception.InnerException is SqliteException { SqliteErrorCode: 19 };

    private static ResponsibilityDefinitionRecord ToRecord(
        ResponsibilityDefinitionEntity entity) =>
        new(
            entity.ResponsibilityId,
            entity.OrganizationId,
            entity.Code,
            entity.Title,
            entity.Description,
            entity.Category,
            entity.Status,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.RowVersion,
            entity.SourceTemplateVersionId,
            entity.SourceTemplateElementKey);

    private static OrganizationalRoleRecord ToRecord(OrganizationalRoleEntity entity) =>
        new(
            entity.OrgRoleId,
            entity.OrganizationId,
            entity.Code,
            entity.Name,
            entity.Description,
            entity.ScopeKind,
            entity.Status,
            entity.SourceTemplateVersionId,
            entity.SourceTemplateElementKey,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.RowVersion);

    private static ApprovalAuthorityRecord ToRecord(ApprovalAuthorityEntity entity) =>
        new(
            entity.AuthorityId,
            entity.OrganizationId,
            entity.AuthorityCode,
            entity.Title,
            entity.Description,
            entity.ActionScope,
            entity.RequiresHuman,
            entity.IncludeAncestorUnitScopes,
            entity.Status,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.RowVersion);

    private static RoleAuthorityRecord ToRecord(OrganizationalRoleAuthorityEntity entity) =>
        new(
            entity.OrgRoleId,
            entity.AuthorityId,
            entity.OrganizationId,
            entity.ConstraintJson,
            entity.CreatedAt);

    private static RoleResponsibilityRecord ToRecord(
        OrganizationalRoleResponsibilityEntity entity) =>
        new(
            entity.OrgRoleId,
            entity.ResponsibilityId,
            entity.OrganizationId,
            entity.CreatedAt);

    private static OrganizationalRoleAssignmentRecord ToRecord(
        OrganizationalRoleAssignmentEntity entity) =>
        new(
            entity.AssignmentId,
            entity.OrganizationId,
            entity.OrgRoleId,
            entity.HolderKind,
            entity.HumanMemberId,
            entity.AgentId,
            entity.ScopeKind,
            entity.ScopeUnitId,
            entity.EffectiveFrom,
            entity.EffectiveTo,
            entity.Status,
            entity.AssignedByPrincipalId,
            entity.Notes,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.RowVersion);

    private static ResponsibilityAssignmentRecord ToRecord(
        ResponsibilityAssignmentEntity entity) =>
        new(
            entity.AssignmentId,
            entity.OrganizationId,
            entity.ResponsibilityId,
            entity.TargetKind,
            entity.OrgRoleId,
            entity.ScopeUnitId,
            entity.PositionId,
            entity.HumanMemberId,
            entity.AgentId,
            entity.EffectiveFrom,
            entity.EffectiveTo,
            entity.Status,
            entity.Source,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.RowVersion);
}
