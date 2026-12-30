using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoryForge.Data;

namespace StoryForge.Workforce.Data;

internal sealed class WorkforceRepository :
    IWorkforceMemberRepository,
    IWorkforceAgentRepository,
    IWorkforceJobRepository
{
    private readonly WorkforceDbContext _context;
    private readonly TrustedDataScopeSource _trustedScopes;

    public WorkforceRepository(
        WorkforceDbContext context,
        TrustedDataScopeSource? trustedScopes = null)
    {
        _context = context;
        _trustedScopes =
            trustedScopes ?? WorkforceModuleDatabase.CreateHostTrustedScopeSource();
    }

    // ---- Members ---------------------------------------------------------

    public async Task<HumanMemberRecord> CreateMemberAsync(
        HumanMemberRecord record,
        CancellationToken cancellationToken)
    {
        UseOrg(record.OrganizationId);
        var entity = new HumanMemberEntity
        {
            MemberId = record.MemberId,
            OrganizationId = record.OrganizationId,
            UserId = record.UserId,
            GivenName = record.GivenName,
            FamilyName = record.FamilyName,
            DisplayName = record.DisplayName,
            Status = record.Status,
            PrimaryEngagementType = record.PrimaryEngagementType,
            EmploymentStartDate = record.EmploymentStartDate,
            EmploymentEndDate = record.EmploymentEndDate,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            RowVersion = record.RowVersion,
        };
        _context.Members.Add(entity);
        await SaveAsync(
                cancellationToken,
                "A member with this identifier or active user link already exists.",
                WorkforceErrorCodes.ActiveUserLinkExists)
            .ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<HumanMemberRecord?> UpdateMemberAsync(
        HumanMemberRecord record,
        int expectedRowVersion,
        CancellationToken cancellationToken)
    {
        UseOrg(record.OrganizationId);
        var entity = await _context.Members
            .SingleOrDefaultAsync(
                item => item.MemberId == record.MemberId
                    && item.OrganizationId == record.OrganizationId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "member");
        entity.UserId = record.UserId;
        entity.GivenName = record.GivenName;
        entity.FamilyName = record.FamilyName;
        entity.DisplayName = record.DisplayName;
        entity.Status = record.Status;
        entity.PrimaryEngagementType = record.PrimaryEngagementType;
        entity.EmploymentStartDate = record.EmploymentStartDate;
        entity.EmploymentEndDate = record.EmploymentEndDate;
        entity.UpdatedAt = record.UpdatedAt;
        entity.RowVersion = expectedRowVersion + 1;
        await SaveAsync(
                cancellationToken,
                "Another active member is already linked to this user.",
                WorkforceErrorCodes.ActiveUserLinkExists)
            .ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<HumanMemberRecord?> EndMemberAsync(
        HumanMemberRecord record,
        DateOnly endDate,
        string? reason,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        UseOrg(record.OrganizationId);
        var entity = await _context.Members
            .SingleOrDefaultAsync(
                item => item.MemberId == record.MemberId
                    && item.OrganizationId == record.OrganizationId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "member");
        if (entity.Status == WorkforceMemberStatuses.Ended)
        {
            throw new WorkforceConflictException(
                "The member is already ended.",
                WorkforceErrorCodes.MemberEnded);
        }

        var engagements = await _context.Engagements
            .Where(item => item.OrganizationId == record.OrganizationId
                && item.MemberId == record.MemberId
                && (item.Status == EngagementStatuses.Active
                    || item.Status == EngagementStatuses.Future))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var transaction = await DatabaseTransactionScope.BeginAsync(_context, cancellationToken).ConfigureAwait(false);
        foreach (var engagement in engagements)
        {
            if (engagement.StartDate > endDate)
            {
                engagement.Status = EngagementStatuses.Cancelled;
                engagement.EndDate = null;
            }
            else
            {
                engagement.Status = EngagementStatuses.Ended;
                engagement.EndDate = endDate;
            }

            engagement.ReasonForEnding = reason;
            engagement.UpdatedAt = updatedAt;
            engagement.RowVersion = checked(engagement.RowVersion + 1);
        }

        entity.UserId = record.UserId;
        entity.GivenName = record.GivenName;
        entity.FamilyName = record.FamilyName;
        entity.DisplayName = record.DisplayName;
        entity.Status = record.Status;
        entity.PrimaryEngagementType = record.PrimaryEngagementType;
        entity.EmploymentStartDate = record.EmploymentStartDate;
        entity.EmploymentEndDate = record.EmploymentEndDate;
        entity.UpdatedAt = record.UpdatedAt;
        entity.RowVersion = checked(expectedRowVersion + 1);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<HumanMemberRecord?> GetMemberAsync(
        string organizationId,
        string memberId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.Members
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.MemberId == memberId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<HumanMemberRecord>> ListMembersAsync(
        string organizationId,
        bool includeEnded,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var query = _context.Members
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (!includeEnded)
        {
            query = query.Where(item => item.Status != WorkforceMemberStatuses.Ended);
        }

        return await query
            .OrderBy(item => item.DisplayName)
            .ThenBy(item => item.MemberId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> HasActiveMemberForUserAsync(
        string organizationId,
        string userId,
        string? excludeMemberId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        return await _context.Members
            .AsNoTracking()
            .AnyAsync(
                item => item.OrganizationId == organizationId
                    && item.UserId == userId
                    && item.Status != WorkforceMemberStatuses.Ended
                    && (excludeMemberId == null || item.MemberId != excludeMemberId),
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<MemberEngagementRecord> CreateEngagementAsync(
        MemberEngagementRecord record,
        CancellationToken cancellationToken)
    {
        UseOrg(record.OrganizationId);
        var entity = new MemberEngagementEntity
        {
            EngagementId = record.EngagementId,
            OrganizationId = record.OrganizationId,
            MemberId = record.MemberId,
            EngagementType = record.EngagementType,
            Status = record.Status,
            StartDate = record.StartDate,
            EndDate = record.EndDate,
            JobTitleText = record.JobTitleText,
            ReasonForEnding = record.ReasonForEnding,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            RowVersion = record.RowVersion,
        };
        _context.Engagements.Add(entity);
        await SaveAsync(
                cancellationToken,
                "The engagement already exists.",
                WorkforceErrorCodes.AlreadyExists)
            .ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<MemberEngagementRecord?> EndEngagementAsync(
        string organizationId,
        string engagementId,
        DateOnly endDate,
        string? reasonForEnding,
        int expectedRowVersion,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.Engagements
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.EngagementId == engagementId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "engagement");
        entity.Status = EngagementStatuses.Ended;
        entity.EndDate = endDate;
        entity.ReasonForEnding = reasonForEnding;
        entity.UpdatedAt = now;
        entity.RowVersion = expectedRowVersion + 1;
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<MemberEngagementRecord?> GetEngagementAsync(
        string organizationId,
        string engagementId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.Engagements
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.EngagementId == engagementId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<MemberEngagementRecord>> ListEngagementsAsync(
        string organizationId,
        string memberId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        return await _context.Engagements
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.MemberId == memberId)
            .OrderByDescending(item => item.StartDate)
            .ThenBy(item => item.EngagementId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> HasOverlappingEngagementAsync(
        string organizationId,
        string memberId,
        DateOnly startDate,
        DateOnly? endDate,
        string? excludeEngagementId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var existing = await _context.Engagements
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.MemberId == memberId
                && item.Status != EngagementStatuses.Cancelled
                && (excludeEngagementId == null || item.EngagementId != excludeEngagementId))
            .Select(item => new { item.StartDate, item.EndDate })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return existing.Any(item =>
            item.StartDate <= (endDate ?? DateOnly.MaxValue)
            && startDate <= (item.EndDate ?? DateOnly.MaxValue));
    }

    public async Task<MemberContactPointRecord> AddContactPointAsync(
        MemberContactPointRecord record,
        bool clearOtherPrimaries,
        CancellationToken cancellationToken)
    {
        UseOrg(record.OrganizationId);
        if (clearOtherPrimaries)
        {
            var others = await _context.ContactPoints
                .Where(item => item.OrganizationId == record.OrganizationId
                    && item.MemberId == record.MemberId
                    && item.Kind == record.Kind
                    && item.IsPrimary)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            foreach (var other in others)
            {
                other.IsPrimary = false;
                other.UpdatedAt = record.CreatedAt;
            }
        }

        var entity = new MemberContactPointEntity
        {
            ContactPointId = record.ContactPointId,
            OrganizationId = record.OrganizationId,
            MemberId = record.MemberId,
            Kind = record.Kind,
            Value = record.Value,
            IsPrimary = record.IsPrimary,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
        };
        _context.ContactPoints.Add(entity);
        await SaveAsync(
                cancellationToken,
                "The contact point already exists.",
                WorkforceErrorCodes.AlreadyExists)
            .ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<IReadOnlyList<MemberContactPointRecord>> ListContactPointsAsync(
        string organizationId,
        string memberId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        return await _context.ContactPoints
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.MemberId == memberId)
            .OrderByDescending(item => item.IsPrimary)
            .ThenBy(item => item.CreatedAt)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    // ---- Agents ----------------------------------------------------------

    public async Task<AgentDefinitionRecord> CreateDefinitionAsync(
        AgentDefinitionRecord record,
        CancellationToken cancellationToken)
    {
        UseOrg(record.OrganizationId);
        var entity = new AgentDefinitionEntity
        {
            DefinitionId = record.DefinitionId,
            OrganizationId = record.OrganizationId,
            Key = record.Key,
            Name = record.Name,
            Purpose = record.Purpose,
            DefinitionVersion = record.DefinitionVersion,
            Status = record.Status,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            RowVersion = record.RowVersion,
        };
        _context.AgentDefinitions.Add(entity);
        await SaveAsync(
                cancellationToken,
                "An agent definition with this key and version already exists.",
                WorkforceErrorCodes.AlreadyExists)
            .ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<AgentDefinitionRecord?> GetDefinitionAsync(
        string organizationId,
        string definitionId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.AgentDefinitions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.DefinitionId == definitionId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<AgentDefinitionRecord?> GetDefinitionByKeyAsync(
        string organizationId,
        string key,
        string definitionVersion,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.AgentDefinitions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.Key == key
                    && item.DefinitionVersion == definitionVersion,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<AgentDefinitionRecord>> ListDefinitionsAsync(
        string organizationId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        return await _context.AgentDefinitions
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId)
            .OrderBy(item => item.Key)
            .ThenBy(item => item.DefinitionId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<AgentDefinitionRecord?> UpdateDefinitionStatusAsync(
        string organizationId,
        string definitionId,
        string status,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.AgentDefinitions
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.DefinitionId == definitionId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "agent definition");
        entity.Status = status;
        entity.UpdatedAt = updatedAt;
        entity.RowVersion = expectedRowVersion + 1;
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<WorkforceAgentRecord> CreateAgentAsync(
        WorkforceAgentRecord record,
        AgentLifecycleEventRecord? lifecycleEvent,
        CancellationToken cancellationToken)
    {
        UseOrg(record.OrganizationId);
        var entity = new WorkforceAgentEntity
        {
            AgentId = record.AgentId,
            OrganizationId = record.OrganizationId,
            DefinitionId = record.DefinitionId,
            DisplayName = record.DisplayName,
            Lifecycle = record.Lifecycle,
            ConfigurationRevision = record.ConfigurationRevision,
            OperationalStatus = record.OperationalStatus,
            SuspendedReason = record.SuspendedReason,
            EffectiveFrom = record.EffectiveFrom,
            RetiredAt = record.RetiredAt,
            SupersededByAgentId = record.SupersededByAgentId,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            RowVersion = record.RowVersion,
        };
        _context.Agents.Add(entity);
        if (lifecycleEvent is null)
        {
            await SaveAsync(
                    cancellationToken,
                    "An agent with this identifier already exists.",
                    WorkforceErrorCodes.AlreadyExists)
                .ConfigureAwait(false);
            return ToRecord(entity);
        }

        await using var transaction = await DatabaseTransactionScope.BeginAsync(_context, cancellationToken).ConfigureAwait(false);
        await SaveAsync(
                cancellationToken,
                "An agent with this identifier already exists.",
                WorkforceErrorCodes.AlreadyExists)
            .ConfigureAwait(false);
        _context.LifecycleEvents.Add(ToEntity(lifecycleEvent));
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<WorkforceAgentRecord?> GetAgentAsync(
        string organizationId,
        string agentId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.Agents
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.AgentId == agentId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<WorkforceAgentRecord>> ListAgentsAsync(
        string organizationId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        return await _context.Agents
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId)
            .OrderBy(item => item.DisplayName)
            .ThenBy(item => item.AgentId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<WorkforceAgentRecord?> UpdateAgentStateAsync(
        string organizationId,
        string agentId,
        string lifecycle,
        string operationalStatus,
        string? suspendedReason,
        DateOnly? effectiveFrom,
        DateTimeOffset? retiredAt,
        string? supersededByAgentId,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        AgentLifecycleEventRecord? lifecycleEvent,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.Agents
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.AgentId == agentId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "agent");
        entity.Lifecycle = lifecycle;
        entity.OperationalStatus = operationalStatus;
        entity.SuspendedReason = suspendedReason;
        entity.EffectiveFrom = effectiveFrom;
        entity.RetiredAt = retiredAt;
        entity.SupersededByAgentId = supersededByAgentId;
        entity.UpdatedAt = updatedAt;
        entity.RowVersion = expectedRowVersion + 1;
        if (lifecycleEvent is null)
        {
            await SaveAsync(cancellationToken).ConfigureAwait(false);
            return ToRecord(entity);
        }

        await using var transaction = await DatabaseTransactionScope.BeginAsync(_context, cancellationToken).ConfigureAwait(false);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        _context.LifecycleEvents.Add(ToEntity(lifecycleEvent));
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<WorkforceAgentRecord?> UpdateConfigurationRevisionAsync(
        string organizationId,
        string agentId,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.Agents
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.AgentId == agentId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "agent");
        entity.ConfigurationRevision = checked(entity.ConfigurationRevision + 1);
        entity.UpdatedAt = updatedAt;
        entity.RowVersion = expectedRowVersion + 1;
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<bool> HasCapabilityAsync(
        string organizationId,
        string agentId,
        string capabilityCode,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        return await _context.Capabilities
            .AsNoTracking()
            .AnyAsync(
                item => item.OrganizationId == organizationId
                    && item.AgentId == agentId
                    && item.CapabilityCode == capabilityCode,
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<AgentCapabilityRecord> AddCapabilityAsync(
        AgentCapabilityRecord record,
        AgentLifecycleEventRecord? lifecycleEvent,
        CancellationToken cancellationToken)
    {
        UseOrg(record.OrganizationId);
        var entity = new AgentCapabilityEntity
        {
            CapabilityId = record.CapabilityId,
            OrganizationId = record.OrganizationId,
            AgentId = record.AgentId,
            CapabilityCode = record.CapabilityCode,
            CreatedAt = record.CreatedAt,
        };
        _context.Capabilities.Add(entity);
        if (lifecycleEvent is null)
        {
            await SaveAsync(
                    cancellationToken,
                    "The capability is already assigned to this agent.",
                    WorkforceErrorCodes.AlreadyExists)
                .ConfigureAwait(false);
            return ToRecord(entity);
        }

        await using var transaction = await DatabaseTransactionScope.BeginAsync(_context, cancellationToken).ConfigureAwait(false);
        await SaveAsync(
                cancellationToken,
                "The capability is already assigned to this agent.",
                WorkforceErrorCodes.AlreadyExists)
            .ConfigureAwait(false);
        _context.LifecycleEvents.Add(ToEntity(lifecycleEvent));
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<bool> RemoveCapabilityAsync(
        string organizationId,
        string agentId,
        string capabilityCode,
        AgentLifecycleEventRecord? lifecycleEvent,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.Capabilities
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.AgentId == agentId
                    && item.CapabilityCode == capabilityCode,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return false;
        }

        _context.Capabilities.Remove(entity);
        if (lifecycleEvent is null)
        {
            await SaveAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }

        await using var transaction = await DatabaseTransactionScope.BeginAsync(_context, cancellationToken).ConfigureAwait(false);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        _context.LifecycleEvents.Add(ToEntity(lifecycleEvent));
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<IReadOnlyList<AgentCapabilityRecord>> ListCapabilitiesAsync(
        string organizationId,
        string agentId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        return await _context.Capabilities
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.AgentId == agentId)
            .OrderBy(item => item.CapabilityCode)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<AgentServiceBindingRecord> BindServiceIdentityAsync(
        AgentServiceBindingRecord binding,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        UseOrg(binding.OrganizationId);
        var active = await _context.Bindings
            .Where(item => item.OrganizationId == binding.OrganizationId
                && item.UnboundAt == null
                && (item.ServiceIdentityId == binding.ServiceIdentityId
                    || (item.AgentId == binding.AgentId
                        && item.BindingRole == binding.BindingRole)))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var existing in active)
        {
            existing.UnboundAt = now;
        }

        var entity = new AgentServiceBindingEntity
        {
            BindingId = binding.BindingId,
            OrganizationId = binding.OrganizationId,
            AgentId = binding.AgentId,
            ServiceIdentityId = binding.ServiceIdentityId,
            BindingRole = binding.BindingRole,
            BoundAt = binding.BoundAt,
            UnboundAt = null,
            BoundBy = binding.BoundBy,
        };
        _context.Bindings.Add(entity);
        await SaveAsync(
                cancellationToken,
                "The service identity is already bound to an active agent.",
                WorkforceErrorCodes.ServiceIdentityBound)
            .ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<AgentServiceBindingRecord?> UnbindServiceIdentityAsync(
        string organizationId,
        string bindingId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.Bindings
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.BindingId == bindingId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null || entity.UnboundAt is not null)
        {
            return null;
        }

        entity.UnboundAt = now;
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<IReadOnlyList<AgentServiceBindingRecord>> ListBindingsAsync(
        string organizationId,
        string agentId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        return await _context.Bindings
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.AgentId == agentId)
            .OrderByDescending(item => item.BoundAt)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AgentLifecycleEventRecord>> ListLifecycleEventsAsync(
        string organizationId,
        string agentId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        return await _context.LifecycleEvents
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.AgentId == agentId)
            .OrderBy(item => item.OccurredAt)
            .ThenBy(item => item.EventId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<AgentAssignmentRecord> CreateAssignmentAsync(
        AgentAssignmentRecord record,
        CancellationToken cancellationToken)
    {
        UseOrg(record.OrganizationId);
        var entity = new AgentAssignmentEntity
        {
            AgentAssignmentId = record.AgentAssignmentId,
            OrganizationId = record.OrganizationId,
            AgentId = record.AgentId,
            TargetKind = record.TargetKind,
            TargetId = record.TargetId,
            EffectiveFrom = record.EffectiveFrom,
            EffectiveTo = record.EffectiveTo,
            Status = record.Status,
            AssignedBy = record.AssignedBy,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            RowVersion = record.RowVersion,
        };
        _context.Assignments.Add(entity);
        await SaveAsync(
                cancellationToken,
                "The assignment already exists.",
                WorkforceErrorCodes.AlreadyExists)
            .ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<AgentAssignmentRecord?> EndAssignmentAsync(
        string organizationId,
        string assignmentId,
        DateOnly effectiveTo,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.Assignments
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.AgentAssignmentId == assignmentId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "assignment");
        entity.EffectiveTo = effectiveTo;
        entity.Status = AgentAssignmentStatuses.Ended;
        entity.UpdatedAt = updatedAt;
        entity.RowVersion = expectedRowVersion + 1;
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<AgentAssignmentRecord?> GetAssignmentAsync(
        string organizationId,
        string assignmentId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.Assignments
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.AgentAssignmentId == assignmentId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<AgentAssignmentRecord>> ListAssignmentsAsync(
        string organizationId,
        string agentId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        return await _context.Assignments
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.AgentId == agentId)
            .OrderByDescending(item => item.EffectiveFrom)
            .ThenBy(item => item.AgentAssignmentId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    // ---- Jobs ------------------------------------------------------------

    public async Task<JobDefinitionRecord> CreateJobDefinitionAsync(
        JobDefinitionRecord record,
        CancellationToken cancellationToken)
    {
        UseOrg(record.OrganizationId);
        var entity = new JobDefinitionEntity
        {
            JobDefinitionId = record.JobDefinitionId,
            OrganizationId = record.OrganizationId,
            Code = record.Code,
            JobFamily = record.JobFamily,
            Status = record.Status,
            SourceTemplateVersionId = record.SourceTemplateVersionId,
            SourceTemplateElementKey = record.SourceTemplateElementKey,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            RowVersion = record.RowVersion,
        };
        _context.JobDefinitions.Add(entity);
        await SaveAsync(
                cancellationToken,
                "A job definition with this code already exists.",
                WorkforceErrorCodes.AlreadyExists)
            .ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<JobDefinitionRecord?> GetJobDefinitionAsync(
        string organizationId,
        string jobDefinitionId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.JobDefinitions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.JobDefinitionId == jobDefinitionId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<JobDefinitionRecord?> GetJobDefinitionByCodeAsync(
        string organizationId,
        string code,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.JobDefinitions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.Code == code,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<JobDefinitionRecord>> ListJobDefinitionsAsync(
        string organizationId,
        bool includeArchived,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var query = _context.JobDefinitions
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (!includeArchived)
        {
            query = query.Where(item => item.Status != JobDefinitionStatuses.Archived);
        }

        return await query
            .OrderBy(item => item.Code)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<JobDefinitionRecord?> ArchiveJobDefinitionAsync(
        string organizationId,
        string jobDefinitionId,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.JobDefinitions
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.JobDefinitionId == jobDefinitionId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "job definition");
        entity.Status = JobDefinitionStatuses.Archived;
        entity.UpdatedAt = updatedAt;
        entity.RowVersion = expectedRowVersion + 1;
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<JobVersionDetail> CreateVersionAsync(
        JobDefinitionVersionRecord version,
        IReadOnlyList<JobDefinitionDutyRecord> duties,
        CancellationToken cancellationToken)
    {
        UseOrg(version.OrganizationId);
        var entity = new JobDefinitionVersionEntity
        {
            JobVersionId = version.JobVersionId,
            OrganizationId = version.OrganizationId,
            JobDefinitionId = version.JobDefinitionId,
            VersionNo = version.VersionNo,
            Title = version.Title,
            Level = version.Level,
            Summary = version.Summary,
            Qualifications = version.Qualifications,
            EffectiveFrom = version.EffectiveFrom,
            EffectiveTo = version.EffectiveTo,
            Status = version.Status,
            SourceTemplateVersionId = version.SourceTemplateVersionId,
            SourceTemplateElementKey = version.SourceTemplateElementKey,
            CreatedAt = version.CreatedAt,
            UpdatedAt = version.UpdatedAt,
            RowVersion = version.RowVersion,
        };
        _context.JobVersions.Add(entity);
        var dutyEntities = duties.Select(ToEntity).ToArray();
        await using var transaction = await DatabaseTransactionScope.BeginAsync(_context, cancellationToken).ConfigureAwait(false);
        await SaveAsync(
                cancellationToken,
                "A job version with this number already exists.",
                WorkforceErrorCodes.AlreadyExists)
            .ConfigureAwait(false);
        _context.JobDuties.AddRange(dutyEntities);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new JobVersionDetail(
            ToRecord(entity),
            dutyEntities
                .OrderBy(item => item.SortOrder)
                .Select(ToRecord)
                .ToArray());
    }

    public async Task<JobVersionDetail?> GetVersionAsync(
        string organizationId,
        string jobVersionId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.JobVersions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.JobVersionId == jobVersionId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        return await LoadDetailAsync(entity, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<JobVersionDetail>> ListVersionsAsync(
        string organizationId,
        string jobDefinitionId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var versions = await _context.JobVersions
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.JobDefinitionId == jobDefinitionId)
            .OrderBy(item => item.VersionNo)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var result = new List<JobVersionDetail>(versions.Count);
        foreach (var version in versions)
        {
            result.Add(await LoadDetailAsync(version, cancellationToken).ConfigureAwait(false));
        }

        return result;
    }

    public async Task<JobVersionDetail?> UpdateDraftVersionAsync(
        JobDefinitionVersionRecord version,
        IReadOnlyList<JobDefinitionDutyRecord> duties,
        int expectedRowVersion,
        CancellationToken cancellationToken)
    {
        UseOrg(version.OrganizationId);
        var entity = await _context.JobVersions
            .SingleOrDefaultAsync(
                item => item.OrganizationId == version.OrganizationId
                    && item.JobVersionId == version.JobVersionId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "job version");
        if (entity.Status != JobVersionStatuses.Draft)
        {
            throw new WorkforceConflictException(
                "A published job version is immutable.",
                WorkforceErrorCodes.JobPublishedImmutable);
        }

        entity.Title = version.Title;
        entity.Level = version.Level;
        entity.Summary = version.Summary;
        entity.Qualifications = version.Qualifications;
        entity.EffectiveFrom = version.EffectiveFrom;
        entity.EffectiveTo = version.EffectiveTo;
        entity.UpdatedAt = version.UpdatedAt;
        entity.RowVersion = expectedRowVersion + 1;
        var oldDuties = await _context.JobDuties
            .Where(item => item.OrganizationId == version.OrganizationId
                && item.JobVersionId == version.JobVersionId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var dutyEntities = duties.Select(ToEntity).ToArray();
        await using var transaction = await DatabaseTransactionScope.BeginAsync(_context, cancellationToken).ConfigureAwait(false);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        _context.JobDuties.RemoveRange(oldDuties);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        _context.JobDuties.AddRange(dutyEntities);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new JobVersionDetail(
            ToRecord(entity),
            dutyEntities
                .OrderBy(item => item.SortOrder)
                .Select(ToRecord)
                .ToArray());
    }

    public async Task<JobVersionDetail?> PublishVersionAsync(
        string organizationId,
        string jobVersionId,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.JobVersions
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.JobVersionId == jobVersionId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "job version");
        if (entity.Status != JobVersionStatuses.Draft)
        {
            throw new WorkforceConflictException(
                "Only a draft job version can be published.",
                WorkforceErrorCodes.JobPublishedImmutable);
        }

        var existingVersions = await _context.JobVersions
            .Where(item => item.OrganizationId == organizationId
                && item.JobDefinitionId == entity.JobDefinitionId
                && item.Status != JobVersionStatuses.Draft
                && item.JobVersionId != jobVersionId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var retiring = new List<JobDefinitionVersionEntity>();
        foreach (var previous in existingVersions)
        {
            if (previous.Status == JobVersionStatuses.Active
                && previous.EffectiveTo is null)
            {
                if (previous.EffectiveFrom >= entity.EffectiveFrom)
                {
                    throw new WorkforceConflictException(
                        "The new job version must start after the current active version.",
                        WorkforceErrorCodes.JobVersionOverlap);
                }

                retiring.Add(previous);
                continue;
            }

            var previousEnd = previous.EffectiveTo ?? DateOnly.MaxValue;
            var newEnd = entity.EffectiveTo ?? DateOnly.MaxValue;
            if (previous.EffectiveFrom <= newEnd && previousEnd >= entity.EffectiveFrom)
            {
                throw new WorkforceConflictException(
                    "The new job version overlaps an existing published version.",
                    WorkforceErrorCodes.JobVersionOverlap);
            }
        }

        await using var transaction = await DatabaseTransactionScope.BeginAsync(_context, cancellationToken).ConfigureAwait(false);
        foreach (var previous in retiring)
        {
            previous.EffectiveTo = entity.EffectiveFrom.AddDays(-1);
            previous.Status = JobVersionStatuses.Retired;
            previous.UpdatedAt = updatedAt;
            previous.RowVersion = checked(previous.RowVersion + 1);
        }

        if (retiring.Count > 0)
        {
            await SaveAsync(cancellationToken).ConfigureAwait(false);
        }

        entity.Status = JobVersionStatuses.Active;
        entity.UpdatedAt = updatedAt;
        entity.RowVersion = expectedRowVersion + 1;
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return await LoadDetailAsync(entity, cancellationToken).ConfigureAwait(false);
    }

    public async Task<JobVersionDetail?> EndVersionAsync(
        string organizationId,
        string jobVersionId,
        DateOnly effectiveTo,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.JobVersions
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.JobVersionId == jobVersionId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "job version");
        entity.EffectiveTo = effectiveTo;
        entity.Status = JobVersionStatuses.Retired;
        entity.UpdatedAt = updatedAt;
        entity.RowVersion = expectedRowVersion + 1;
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return await LoadDetailAsync(entity, cancellationToken).ConfigureAwait(false);
    }

    public async Task<JobVersionDetail?> GetVersionAtDateAsync(
        string organizationId,
        string jobDefinitionId,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.JobVersions
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.JobDefinitionId == jobDefinitionId
                && item.Status != JobVersionStatuses.Draft
                && item.EffectiveFrom <= date
                && (item.EffectiveTo == null || item.EffectiveTo >= date))
            .OrderByDescending(item => item.EffectiveFrom)
            .ThenByDescending(item => item.VersionNo)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return entity is null
            ? null
            : await LoadDetailAsync(entity, cancellationToken).ConfigureAwait(false);
    }

    // ---- Bridge ----------------------------------------------------------

    public async Task AddBridgeRunAsync(
        BridgeRunRecord run,
        CancellationToken cancellationToken)
    {
        UseOrg(run.OrganizationId);
        _context.BridgeRuns.Add(new BridgeRunEntity
        {
            RunId = run.RunId,
            OrganizationId = run.OrganizationId,
            Mode = run.Mode,
            Status = run.Status,
            ActorPrincipalId = run.ActorPrincipalId,
            StartedAt = run.StartedAt,
            CompletedAt = run.CompletedAt,
            SummaryJson = run.SummaryJson,
        });
        await SaveAsync(
                cancellationToken,
                "A bridge run with this identifier already exists.",
                WorkforceErrorCodes.AlreadyExists)
            .ConfigureAwait(false);
    }

    public async Task UpdateBridgeRunAsync(
        string runId,
        string status,
        DateTimeOffset completedAt,
        string summaryJson,
        CancellationToken cancellationToken)
    {
        var entity = await _context.BridgeRuns
            .SingleOrDefaultAsync(item => item.RunId == runId, cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return;
        }

        UseOrg(entity.OrganizationId);
        entity.Status = status;
        entity.CompletedAt = completedAt;
        entity.SummaryJson = summaryJson;
        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<BridgeRunRecord?> GetBridgeRunAsync(
        string runId,
        CancellationToken cancellationToken)
    {
        var entity = await _context.BridgeRuns
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.RunId == runId, cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<BridgeProvenanceRecord>> ListBridgeRecordsAsync(
        string organizationId,
        string? runId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var query = _context.BridgeRecords
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (runId is not null)
        {
            query = query.Where(item => item.RunId == runId);
        }

        return await query
            .OrderBy(item => item.CreatedAt)
            .ThenBy(item => item.RecordId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task AddBridgeRecordAsync(
        BridgeProvenanceRecord record,
        CancellationToken cancellationToken)
    {
        UseOrg(record.OrganizationId);
        _context.BridgeRecords.Add(new BridgeRecordEntity
        {
            RecordId = record.RecordId,
            RunId = record.RunId,
            OrganizationId = record.OrganizationId,
            EntityType = record.EntityType,
            EntityId = record.EntityId,
            SourceKind = record.SourceKind,
            SourceId = record.SourceId,
            CreatedAt = record.CreatedAt,
        });
        await SaveAsync(
                cancellationToken,
                "The bridge provenance record already exists.",
                WorkforceErrorCodes.AlreadyExists)
            .ConfigureAwait(false);
    }

    public async Task RemoveBridgeRecordAsync(
        string recordId,
        CancellationToken cancellationToken)
    {
        var entity = await _context.BridgeRecords
            .SingleOrDefaultAsync(item => item.RecordId == recordId, cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return;
        }

        _context.BridgeRecords.Remove(entity);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> DeleteUnreferencedBridgedEntityAsync(
        string entityType,
        string organizationId,
        string entityId,
        CancellationToken cancellationToken)
    {
        if (entityType == "human_member")
        {
            UseOrg(organizationId);
            var referenced = await _context.Engagements
                .AsNoTracking()
                .AnyAsync(
                    item => item.OrganizationId == organizationId
                        && item.MemberId == entityId,
                    cancellationToken)
                .ConfigureAwait(false)
                || await _context.ContactPoints
                    .AsNoTracking()
                    .AnyAsync(
                        item => item.OrganizationId == organizationId
                            && item.MemberId == entityId,
                        cancellationToken)
                    .ConfigureAwait(false)
                || await _context.PositionAssignments
                    .AsNoTracking()
                    .AnyAsync(
                        item => item.OrganizationId == organizationId
                            && item.HumanMemberId == entityId,
                        cancellationToken)
                    .ConfigureAwait(false)
                || await _context.MemberReportingLines
                    .AsNoTracking()
                    .AnyAsync(
                        item => item.OrganizationId == organizationId
                            && (item.ReportsHumanMemberId == entityId
                                || item.ManagerHumanMemberId == entityId),
                        cancellationToken)
                    .ConfigureAwait(false);
            if (referenced)
            {
                return false;
            }

            var member = await _context.Members
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId
                        && item.MemberId == entityId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (member is null)
            {
                return true;
            }

            _context.Members.Remove(member);
            await SaveAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }

        if (entityType == "agent_service_binding")
        {
            UseOrg(organizationId);
            var binding = await _context.Bindings
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId
                        && item.BindingId == entityId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (binding is null)
            {
                return true;
            }

            _context.Bindings.Remove(binding);
            await SaveAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }

        if (entityType == "workforce_agent")
        {
            UseOrg(organizationId);
            var agent = await _context.Agents
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId
                        && item.AgentId == entityId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (agent is null)
            {
                return true;
            }

            var referenced = await _context.Capabilities
                .AsNoTracking()
                .AnyAsync(
                    item => item.OrganizationId == organizationId
                        && item.AgentId == entityId,
                    cancellationToken)
                .ConfigureAwait(false)
                || await _context.Bindings
                    .AsNoTracking()
                    .AnyAsync(
                        item => item.OrganizationId == organizationId
                            && item.AgentId == entityId,
                        cancellationToken)
                .ConfigureAwait(false)
                || await _context.Assignments
                    .AsNoTracking()
                    .AnyAsync(
                        item => item.OrganizationId == organizationId
                            && item.AgentId == entityId,
                        cancellationToken)
                .ConfigureAwait(false)
                || await _context.LifecycleEvents
                    .AsNoTracking()
                    .AnyAsync(
                        item => item.OrganizationId == organizationId
                            && item.AgentId == entityId,
                        cancellationToken)
                    .ConfigureAwait(false)
                || await _context.PositionAssignments
                    .AsNoTracking()
                    .AnyAsync(
                        item => item.OrganizationId == organizationId
                            && item.AgentId == entityId,
                        cancellationToken)
                    .ConfigureAwait(false)
                || await _context.MemberReportingLines
                    .AsNoTracking()
                    .AnyAsync(
                        item => item.OrganizationId == organizationId
                            && (item.ReportsAgentId == entityId
                                || item.ManagerAgentId == entityId),
                        cancellationToken)
                    .ConfigureAwait(false)
                || await _context.Agents
                    .AsNoTracking()
                    .AnyAsync(
                        item => item.OrganizationId == organizationId
                            && item.SupersededByAgentId == entityId,
                        cancellationToken)
                    .ConfigureAwait(false);
            if (referenced)
            {
                return false;
            }

            _context.Agents.Remove(agent);
            await SaveAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }

        if (entityType == "agent_definition")
        {
            UseOrg(organizationId);
            var definition = await _context.AgentDefinitions
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId
                        && item.DefinitionId == entityId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (definition is null)
            {
                return true;
            }

            var referenced = await _context.Agents
                .AsNoTracking()
                .AnyAsync(
                    item => item.OrganizationId == organizationId
                        && item.DefinitionId == entityId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (referenced)
            {
                return false;
            }

            _context.AgentDefinitions.Remove(definition);
            await SaveAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }

        return false;
    }

    public async Task<int> PurgeAllDataAsync(CancellationToken cancellationToken)
    {
        _context.UseScope(_trustedScopes.CreateScope("workforce-purge"));
        await _context.MemberReportingLines.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.PositionAssignments.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.PositionReporting.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.PositionResponsibilities.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.Positions.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.BridgeRecords.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.BridgeRuns.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.JobDuties.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.JobVersions.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.JobDefinitions.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.Assignments.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.LifecycleEvents.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.Bindings.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.Capabilities.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.Agents.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.AgentDefinitions.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.ContactPoints.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.Engagements.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        return await _context.Members.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    // ---- Helpers ---------------------------------------------------------

    private async Task<JobVersionDetail> LoadDetailAsync(
        JobDefinitionVersionEntity version,
        CancellationToken cancellationToken)
    {
        var duties = await _context.JobDuties
            .AsNoTracking()
            .Where(item => item.OrganizationId == version.OrganizationId
                && item.JobVersionId == version.JobVersionId)
            .OrderBy(item => item.SortOrder)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return new JobVersionDetail(ToRecord(version), duties);
    }

    private void UseOrg(string organizationId) =>
        _context.UseScope(DataScope.ForOrganization(organizationId));

    private static void RequireVersion(int actual, int expected, string entity)
    {
        if (actual != expected)
        {
            throw new WorkforceConflictException(
                $"The {entity} changed since it was read.",
                WorkforceErrorCodes.RowVersionConflict);
        }
    }

    private async Task SaveAsync(
        CancellationToken cancellationToken,
        string? conflictMessage = null,
        string conflictCode = WorkforceErrorCodes.Conflict)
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
            throw new WorkforceConflictException(
                "The record changed since it was read.",
                WorkforceErrorCodes.RowVersionConflict);
        }
        catch (DbUpdateException exception) when (IsConstraintViolation(exception))
        {
            _context.ChangeTracker.Clear();
            throw new WorkforceConflictException(
                conflictMessage ?? "The workforce record conflicts with existing data.",
                conflictCode);
        }
    }

    private static bool IsConstraintViolation(DbUpdateException exception) =>
        exception.InnerException is SqliteException { SqliteErrorCode: 19 };

    private static HumanMemberRecord ToRecord(HumanMemberEntity e) =>
        new(
            e.MemberId, e.OrganizationId, e.UserId, e.GivenName, e.FamilyName,
            e.DisplayName, e.Status, e.PrimaryEngagementType,
            e.EmploymentStartDate, e.EmploymentEndDate, e.CreatedAt, e.UpdatedAt,
            e.RowVersion);

    private static MemberEngagementRecord ToRecord(MemberEngagementEntity e) =>
        new(
            e.EngagementId, e.OrganizationId, e.MemberId, e.EngagementType, e.Status,
            e.StartDate, e.EndDate, e.JobTitleText, e.ReasonForEnding,
            e.CreatedAt, e.UpdatedAt, e.RowVersion);

    private static MemberContactPointRecord ToRecord(MemberContactPointEntity e) =>
        new(
            e.ContactPointId, e.OrganizationId, e.MemberId, e.Kind, e.Value,
            e.IsPrimary, e.CreatedAt, e.UpdatedAt);

    private static AgentDefinitionRecord ToRecord(AgentDefinitionEntity e) =>
        new(
            e.DefinitionId, e.OrganizationId, e.Key, e.Name, e.Purpose,
            e.DefinitionVersion, e.Status, e.CreatedAt, e.UpdatedAt, e.RowVersion);

    private static WorkforceAgentRecord ToRecord(WorkforceAgentEntity e) =>
        new(
            e.AgentId, e.OrganizationId, e.DefinitionId, e.DisplayName, e.Lifecycle,
            e.ConfigurationRevision, e.OperationalStatus, e.SuspendedReason,
            e.EffectiveFrom, e.RetiredAt, e.SupersededByAgentId, e.CreatedAt,
            e.UpdatedAt, e.RowVersion);

    private static AgentCapabilityRecord ToRecord(AgentCapabilityEntity e) =>
        new(e.CapabilityId, e.OrganizationId, e.AgentId, e.CapabilityCode, e.CreatedAt);

    private static AgentServiceBindingRecord ToRecord(AgentServiceBindingEntity e) =>
        new(
            e.BindingId, e.OrganizationId, e.AgentId, e.ServiceIdentityId,
            e.BindingRole, e.BoundAt, e.UnboundAt, e.BoundBy);

    private static AgentLifecycleEventRecord ToRecord(AgentLifecycleEventEntity e) =>
        new(
            e.EventId, e.OrganizationId, e.AgentId, e.EventType, e.Reason,
            e.ActorPrincipalId, e.OccurredAt);

    private static AgentLifecycleEventEntity ToEntity(AgentLifecycleEventRecord record) =>
        new()
        {
            EventId = record.EventId,
            OrganizationId = record.OrganizationId,
            AgentId = record.AgentId,
            EventType = record.EventType,
            Reason = record.Reason,
            ActorPrincipalId = record.ActorPrincipalId,
            OccurredAt = record.OccurredAt,
        };

    private static AgentAssignmentRecord ToRecord(AgentAssignmentEntity e) =>
        new(
            e.AgentAssignmentId, e.OrganizationId, e.AgentId, e.TargetKind,
            e.TargetId, e.EffectiveFrom, e.EffectiveTo, e.Status, e.AssignedBy,
            e.CreatedAt, e.UpdatedAt, e.RowVersion);

    private static JobDefinitionRecord ToRecord(JobDefinitionEntity e) =>
        new(
            e.JobDefinitionId, e.OrganizationId, e.Code, e.JobFamily, e.Status,
            e.CreatedAt, e.UpdatedAt, e.RowVersion,
            e.SourceTemplateVersionId, e.SourceTemplateElementKey);

    private static JobDefinitionVersionRecord ToRecord(JobDefinitionVersionEntity e) =>
        new(
            e.JobVersionId, e.OrganizationId, e.JobDefinitionId, e.VersionNo,
            e.Title, e.Level, e.Summary, e.Qualifications, e.EffectiveFrom,
            e.EffectiveTo, e.Status, e.CreatedAt, e.UpdatedAt, e.RowVersion,
            e.SourceTemplateVersionId, e.SourceTemplateElementKey);

    private static JobDefinitionDutyEntity ToEntity(JobDefinitionDutyRecord record) =>
        new()
        {
            DutyId = record.DutyId,
            OrganizationId = record.OrganizationId,
            JobVersionId = record.JobVersionId,
            Description = record.Description,
            SortOrder = record.SortOrder,
        };

    private static JobDefinitionDutyRecord ToRecord(JobDefinitionDutyEntity e) =>
        new(e.DutyId, e.OrganizationId, e.JobVersionId, e.Description, e.SortOrder);

    private static BridgeRunRecord ToRecord(BridgeRunEntity e) =>
        new(
            e.RunId, e.OrganizationId, e.Mode, e.Status, e.ActorPrincipalId,
            e.StartedAt, e.CompletedAt, e.SummaryJson);

    private static BridgeProvenanceRecord ToRecord(BridgeRecordEntity e) =>
        new(
            e.RecordId, e.RunId, e.OrganizationId, e.EntityType, e.EntityId,
            e.SourceKind, e.SourceId, e.CreatedAt);
}
