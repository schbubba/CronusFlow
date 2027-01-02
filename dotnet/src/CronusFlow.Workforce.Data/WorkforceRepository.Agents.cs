using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Workforce.Data;

internal sealed partial class WorkforceRepository
{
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

}
