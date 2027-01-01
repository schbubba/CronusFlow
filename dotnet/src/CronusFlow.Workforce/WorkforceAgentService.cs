namespace CronusFlow.Workforce;

public sealed class WorkforceAgentService : IWorkforceAgentService
{
    private readonly IWorkforceAgentRepository _repository;
    private readonly TimeProvider _clock;

    public WorkforceAgentService(
        IWorkforceAgentRepository repository,
        TimeProvider? clock = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<WorkforceChangeResult<AgentDefinitionRecord>> CreateDefinitionAsync(
        AgentDefinitionCreate create,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);
        var organizationId = WorkforceRules.RequireOrganizationId(create.OrganizationId);
        var key = WorkforceRules.RequireKey(create.Key);
        var name = WorkforceRules.RequireText(create.Name, "name", WorkforceLimits.MaxNameLength);
        var purpose = WorkforceRules.RequireText(
            create.Purpose,
            "purpose",
            WorkforceLimits.MaxDescriptionLength);
        var version = WorkforceRules.RequireDefinitionVersion(create.DefinitionVersion);
        var actor = WorkforceRules.RequirePrincipalId(create.ActorPrincipalId);
        if (await _repository
                .GetDefinitionByKeyAsync(organizationId, key, version, cancellationToken)
                .ConfigureAwait(false) is not null)
        {
            throw new WorkforceConflictException(
                $"Agent definition key '{key}' version '{version}' already exists.",
                WorkforceErrorCodes.AlreadyExists);
        }

        var now = _clock.GetUtcNow();
        var record = await _repository
            .CreateDefinitionAsync(
                new AgentDefinitionRecord(
                    WorkforceRules.NewDefinitionId(),
                    organizationId,
                    key,
                    name,
                    purpose,
                    version,
                    AgentDefinitionStatuses.Draft,
                    now,
                    now,
                    1),
                cancellationToken)
            .ConfigureAwait(false);
        return new WorkforceChangeResult<AgentDefinitionRecord>(
            record,
            new WorkforceDomainEvent(
                "workforce.agent_definition.created",
                organizationId,
                "agent_definition",
                record.DefinitionId,
                "create_definition",
                now,
                actor));
    }

    public async Task<WorkforceChangeResult<AgentDefinitionRecord>> PublishDefinitionAsync(
        AgentDefinitionStatusChange change,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        var organizationId = WorkforceRules.RequireOrganizationId(change.OrganizationId);
        var definitionId = WorkforceRules.RequireId(change.DefinitionId, "definitionId");
        var actor = WorkforceRules.RequirePrincipalId(change.ActorPrincipalId);
        var expected = WorkforceRules.RequireRowVersion(change.ExpectedRowVersion);
        var existing = await _repository
            .GetDefinitionAsync(organizationId, definitionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Agent definition '{definitionId}' was not found.");
        if (existing.Status != AgentDefinitionStatuses.Draft)
        {
            throw new WorkforceConflictException(
                "Only a draft agent definition can be published.");
        }

        var now = _clock.GetUtcNow();
        var updated = await _repository
            .UpdateDefinitionStatusAsync(
                organizationId,
                definitionId,
                AgentDefinitionStatuses.Published,
                expected,
                now,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Agent definition '{definitionId}' was not found.");
        return new WorkforceChangeResult<AgentDefinitionRecord>(
            updated,
            new WorkforceDomainEvent(
                "workforce.agent_definition.published",
                organizationId,
                "agent_definition",
                updated.DefinitionId,
                "publish",
                now,
                actor));
    }

    public async Task<WorkforceChangeResult<AgentDefinitionRecord>> DeprecateDefinitionAsync(
        AgentDefinitionStatusChange change,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        var organizationId = WorkforceRules.RequireOrganizationId(change.OrganizationId);
        var definitionId = WorkforceRules.RequireId(change.DefinitionId, "definitionId");
        var actor = WorkforceRules.RequirePrincipalId(change.ActorPrincipalId);
        var expected = WorkforceRules.RequireRowVersion(change.ExpectedRowVersion);
        var existing = await _repository
            .GetDefinitionAsync(organizationId, definitionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Agent definition '{definitionId}' was not found.");
        if (existing.Status != AgentDefinitionStatuses.Published)
        {
            throw new WorkforceConflictException(
                "Only a published agent definition can be deprecated.");
        }

        var now = _clock.GetUtcNow();
        var updated = await _repository
            .UpdateDefinitionStatusAsync(
                organizationId,
                definitionId,
                AgentDefinitionStatuses.Deprecated,
                expected,
                now,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Agent definition '{definitionId}' was not found.");
        return new WorkforceChangeResult<AgentDefinitionRecord>(
            updated,
            new WorkforceDomainEvent(
                "workforce.agent_definition.deprecated",
                organizationId,
                "agent_definition",
                updated.DefinitionId,
                "deprecate",
                now,
                actor));
    }

    public async Task<WorkforceChangeResult<WorkforceAgentRecord>> ProvisionAgentAsync(
        AgentProvision provision,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(provision);
        var organizationId = WorkforceRules.RequireOrganizationId(provision.OrganizationId);
        var definitionId = WorkforceRules.RequireId(provision.DefinitionId, "definitionId");
        var displayName = WorkforceRules.RequireText(
            provision.DisplayName,
            "displayName",
            WorkforceLimits.MaxNameLength);
        var effectiveFrom = provision.EffectiveFrom is { } date
            ? WorkforceRules.RequireDate(date, "effectiveFrom")
            : (DateOnly?)null;
        var agentId = provision.AgentId is null
            ? WorkforceRules.NewAgentId()
            : WorkforceRules.RequireId(provision.AgentId, "agentId");
        var actor = WorkforceRules.RequirePrincipalId(provision.ActorPrincipalId);
        var definition = await _repository
            .GetDefinitionAsync(organizationId, definitionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Agent definition '{definitionId}' was not found.");
        if (definition.Status != AgentDefinitionStatuses.Published)
        {
            throw new WorkforceConflictException(
                "An agent can only be provisioned from a published definition.");
        }

        var now = _clock.GetUtcNow();
        var agent = new WorkforceAgentRecord(
            agentId,
            organizationId,
            definitionId,
            displayName,
            AgentLifecycles.Provisioned,
            1,
            AgentOperationalStatuses.Available,
            null,
            effectiveFrom,
            null,
            null,
            now,
            now,
            1);
        var lifecycleEvent = new AgentLifecycleEventRecord(
            WorkforceRules.NewLifecycleEventId(),
            organizationId,
            agentId,
            AgentLifecycleEventTypes.Provisioned,
            null,
            actor,
            now);
        var created = await _repository
            .CreateAgentAsync(agent, lifecycleEvent, cancellationToken)
            .ConfigureAwait(false);
        return new WorkforceChangeResult<WorkforceAgentRecord>(
            created,
            new WorkforceDomainEvent(
                "workforce.agent.provisioned",
                organizationId,
                "workforce_agent",
                created.AgentId,
                "provision",
                now,
                actor));
    }

    public Task<WorkforceChangeResult<WorkforceAgentRecord>> ActivateAgentAsync(
        AgentStateChange change,
        CancellationToken cancellationToken) =>
        TransitionAsync(
            change,
            AgentLifecycles.Active,
            AgentOperationalStatuses.Available,
            AgentLifecycleEventTypes.Activated,
            allowedFrom: [AgentLifecycles.Provisioned],
            "workforce.agent.activated",
            "activate",
            cancellationToken);

    public Task<WorkforceChangeResult<WorkforceAgentRecord>> SuspendAgentAsync(
        AgentStateChange change,
        CancellationToken cancellationToken) =>
        TransitionAsync(
            change,
            AgentLifecycles.Suspended,
            AgentOperationalStatuses.Disabled,
            AgentLifecycleEventTypes.Suspended,
            allowedFrom: [AgentLifecycles.Active],
            "workforce.agent.suspended",
            "suspend",
            cancellationToken,
            requireReason: true);

    public Task<WorkforceChangeResult<WorkforceAgentRecord>> ResumeAgentAsync(
        AgentStateChange change,
        CancellationToken cancellationToken) =>
        TransitionAsync(
            change,
            AgentLifecycles.Active,
            AgentOperationalStatuses.Available,
            AgentLifecycleEventTypes.Resumed,
            allowedFrom: [AgentLifecycles.Suspended],
            "workforce.agent.resumed",
            "resume",
            cancellationToken);

    public Task<WorkforceChangeResult<WorkforceAgentRecord>> RetireAgentAsync(
        AgentStateChange change,
        CancellationToken cancellationToken) =>
        TransitionAsync(
            change,
            AgentLifecycles.Retired,
            AgentOperationalStatuses.Disabled,
            AgentLifecycleEventTypes.Retired,
            allowedFrom:
            [
                AgentLifecycles.Provisioned,
                AgentLifecycles.Active,
                AgentLifecycles.Suspended,
            ],
            "workforce.agent.retired",
            "retire",
            cancellationToken,
            retire: true);

    public async Task<WorkforceChangeResult<WorkforceAgentRecord>> ReplaceAgentAsync(
        AgentReplace replace,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(replace);
        var organizationId = WorkforceRules.RequireOrganizationId(replace.OrganizationId);
        var agentId = WorkforceRules.RequireId(replace.AgentId, "agentId");
        var successorId = WorkforceRules.RequireId(replace.SuccessorAgentId, "successorAgentId");
        if (string.Equals(agentId, successorId, StringComparison.Ordinal))
        {
            throw new WorkforceValidationException("An agent cannot replace itself.");
        }

        var actor = WorkforceRules.RequirePrincipalId(replace.ActorPrincipalId);
        var expected = WorkforceRules.RequireRowVersion(replace.ExpectedRowVersion);
        var reason = WorkforceRules.NormalizeText(
            replace.Reason,
            "reason",
            WorkforceLimits.MaxReasonLength);
        var existing = await _repository
            .GetAgentAsync(organizationId, agentId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Agent '{agentId}' was not found.");
        if (existing.Lifecycle == AgentLifecycles.Retired)
        {
            throw new WorkforceConflictException(
                "A retired agent cannot be replaced.",
                WorkforceErrorCodes.AgentRetired);
        }

        var successor = await _repository
            .GetAgentAsync(organizationId, successorId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Successor agent '{successorId}' was not found.");
        if (successor.Lifecycle == AgentLifecycles.Retired)
        {
            throw new WorkforceConflictException(
                "A retired agent cannot be a successor.",
                WorkforceErrorCodes.AgentRetired);
        }

        var now = _clock.GetUtcNow();
        var lifecycleEvent = new AgentLifecycleEventRecord(
            WorkforceRules.NewLifecycleEventId(),
            organizationId,
            agentId,
            AgentLifecycleEventTypes.Replaced,
            reason,
            actor,
            now);
        var updated = await _repository
            .UpdateAgentStateAsync(
                organizationId,
                agentId,
                AgentLifecycles.Retired,
                AgentOperationalStatuses.Disabled,
                null,
                existing.EffectiveFrom,
                now,
                successorId,
                expected,
                now,
                lifecycleEvent,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Agent '{agentId}' was not found.");
        return new WorkforceChangeResult<WorkforceAgentRecord>(
            updated,
            new WorkforceDomainEvent(
                "workforce.agent.replaced",
                organizationId,
                "workforce_agent",
                updated.AgentId,
                "replace",
                now,
                actor,
                reason));
    }

    public async Task<WorkforceChangeResult<WorkforceAgentRecord>> UpdateConfigurationAsync(
        AgentStateChange change,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        var organizationId = WorkforceRules.RequireOrganizationId(change.OrganizationId);
        var agentId = WorkforceRules.RequireId(change.AgentId, "agentId");
        var actor = WorkforceRules.RequirePrincipalId(change.ActorPrincipalId);
        var expected = WorkforceRules.RequireRowVersion(change.ExpectedRowVersion);
        var reason = WorkforceRules.NormalizeText(
            change.Reason,
            "reason",
            WorkforceLimits.MaxReasonLength);
        var existing = await _repository
            .GetAgentAsync(organizationId, agentId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Agent '{agentId}' was not found.");
        if (existing.Lifecycle == AgentLifecycles.Retired)
        {
            throw new WorkforceConflictException(
                "A retired agent cannot be reconfigured.",
                WorkforceErrorCodes.AgentRetired);
        }

        var now = _clock.GetUtcNow();
        var updated = await _repository
            .UpdateConfigurationRevisionAsync(
                organizationId,
                agentId,
                expected,
                now,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Agent '{agentId}' was not found.");
        // Configuration revisions are tracked in security; this event records the
        // workforce-side revision bump without modifying security state.
        return new WorkforceChangeResult<WorkforceAgentRecord>(
            updated,
            new WorkforceDomainEvent(
                "workforce.agent.configuration_changed",
                organizationId,
                "workforce_agent",
                updated.AgentId,
                "configuration_changed",
                now,
                actor,
                reason));
    }

    public async Task<WorkforceChangeResult<AgentCapabilityRecord>> AddCapabilityAsync(
        AgentCapabilityChange change,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        var organizationId = WorkforceRules.RequireOrganizationId(change.OrganizationId);
        var agentId = WorkforceRules.RequireId(change.AgentId, "agentId");
        var code = WorkforceRules.RequireCapabilityCode(change.CapabilityCode);
        var actor = WorkforceRules.RequirePrincipalId(change.ActorPrincipalId);
        var agent = await RequireAgentAsync(organizationId, agentId, cancellationToken)
            .ConfigureAwait(false);
        if (agent.Lifecycle == AgentLifecycles.Retired)
        {
            throw new WorkforceConflictException(
                "A retired agent cannot gain capabilities.",
                WorkforceErrorCodes.AgentRetired);
        }

        if (await _repository
                .HasCapabilityAsync(organizationId, agentId, code, cancellationToken)
                .ConfigureAwait(false))
        {
            throw new WorkforceConflictException(
                $"Capability '{code}' is already present on the agent.",
                WorkforceErrorCodes.AlreadyExists);
        }

        var now = _clock.GetUtcNow();
        var record = await _repository
            .AddCapabilityAsync(
                new AgentCapabilityRecord(
                    WorkforceRules.NewCapabilityId(),
                    organizationId,
                    agentId,
                    code,
                    now),
                new AgentLifecycleEventRecord(
                    WorkforceRules.NewLifecycleEventId(),
                    organizationId,
                    agentId,
                    AgentLifecycleEventTypes.CapabilityChanged,
                    "capability_added:" + code,
                    actor,
                    now),
                cancellationToken)
            .ConfigureAwait(false);
        return new WorkforceChangeResult<AgentCapabilityRecord>(
            record,
            new WorkforceDomainEvent(
                "workforce.agent.capability_added",
                organizationId,
                "agent_capability",
                record.CapabilityId,
                "capability_changed",
                now,
                actor,
                code));
    }

    public async Task<bool> RemoveCapabilityAsync(
        AgentCapabilityChange change,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        var organizationId = WorkforceRules.RequireOrganizationId(change.OrganizationId);
        var agentId = WorkforceRules.RequireId(change.AgentId, "agentId");
        var code = WorkforceRules.RequireCapabilityCode(change.CapabilityCode);
        var actor = WorkforceRules.RequirePrincipalId(change.ActorPrincipalId);
        var agent = await RequireAgentAsync(organizationId, agentId, cancellationToken)
            .ConfigureAwait(false);
        if (agent.Lifecycle == AgentLifecycles.Retired)
        {
            throw new WorkforceConflictException(
                "A retired agent cannot change capabilities.",
                WorkforceErrorCodes.AgentRetired);
        }

        var now = _clock.GetUtcNow();
        return await _repository
            .RemoveCapabilityAsync(
                organizationId,
                agentId,
                code,
                new AgentLifecycleEventRecord(
                    WorkforceRules.NewLifecycleEventId(),
                    organizationId,
                    agentId,
                    AgentLifecycleEventTypes.CapabilityChanged,
                    "capability_removed:" + code,
                    actor,
                    now),
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<WorkforceChangeResult<AgentServiceBindingRecord>> BindServiceIdentityAsync(
        AgentBindServiceIdentity bind,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(bind);
        var organizationId = WorkforceRules.RequireOrganizationId(bind.OrganizationId);
        var agentId = WorkforceRules.RequireId(bind.AgentId, "agentId");
        var serviceIdentityId = WorkforceRules.RequireId(
            bind.ServiceIdentityId,
            "serviceIdentityId");
        var role = WorkforceRules.RequireOneOf(
            bind.BindingRole,
            "bindingRole",
            AgentBindingRoles.IsValid);
        var actor = WorkforceRules.RequirePrincipalId(bind.ActorPrincipalId);
        var agent = await RequireAgentAsync(organizationId, agentId, cancellationToken)
            .ConfigureAwait(false);
        if (agent.Lifecycle == AgentLifecycles.Retired)
        {
            throw new WorkforceConflictException(
                "A retired agent cannot be bound to a service identity.",
                WorkforceErrorCodes.AgentRetired);
        }

        var now = _clock.GetUtcNow();
        var binding = await _repository
            .BindServiceIdentityAsync(
                new AgentServiceBindingRecord(
                    WorkforceRules.NewBindingId(),
                    organizationId,
                    agentId,
                    serviceIdentityId,
                    role,
                    now,
                    null,
                    actor),
                now,
                cancellationToken)
            .ConfigureAwait(false);
        return new WorkforceChangeResult<AgentServiceBindingRecord>(
            binding,
            new WorkforceDomainEvent(
                "workforce.agent.service_bound",
                organizationId,
                "agent_service_binding",
                binding.BindingId,
                "bind_service_identity",
                now,
                actor,
                Source: serviceIdentityId));
    }

    public async Task<WorkforceChangeResult<AgentServiceBindingRecord>> UnbindServiceIdentityAsync(
        AgentUnbindServiceIdentity unbind,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(unbind);
        var organizationId = WorkforceRules.RequireOrganizationId(unbind.OrganizationId);
        var bindingId = WorkforceRules.RequireId(unbind.BindingId, "bindingId");
        var actor = WorkforceRules.RequirePrincipalId(unbind.ActorPrincipalId);
        var now = _clock.GetUtcNow();
        var binding = await _repository
            .UnbindServiceIdentityAsync(organizationId, bindingId, now, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Binding '{bindingId}' was not found.");
        return new WorkforceChangeResult<AgentServiceBindingRecord>(
            binding,
            new WorkforceDomainEvent(
                "workforce.agent.service_unbound",
                organizationId,
                "agent_service_binding",
                binding.BindingId,
                "unbind_service_identity",
                now,
                actor));
    }

    public async Task<WorkforceChangeResult<AgentAssignmentRecord>> AssignAgentAsync(
        AgentAssignmentCreate create,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);
        var organizationId = WorkforceRules.RequireOrganizationId(create.OrganizationId);
        var agentId = WorkforceRules.RequireId(create.AgentId, "agentId");
        var targetKind = WorkforceRules.RequireOneOf(
            create.TargetKind,
            "targetKind",
            AgentAssignmentTargetKinds.IsValid);
        var targetId = WorkforceRules.RequireId(create.TargetId, "targetId");
        var from = WorkforceRules.RequireDate(create.EffectiveFrom, "effectiveFrom");
        var to = create.EffectiveTo is { } end ? WorkforceRules.RequireDate(end, "effectiveTo") : (DateOnly?)null;
        WorkforceRules.RequireDateRange(
            from,
            to,
            WorkforceErrorCodes.ValidationFailed,
            inclusive: true);
        var actor = WorkforceRules.RequirePrincipalId(create.ActorPrincipalId);
        var agent = await RequireAgentAsync(organizationId, agentId, cancellationToken)
            .ConfigureAwait(false);
        if (agent.Lifecycle == AgentLifecycles.Retired)
        {
            throw new WorkforceConflictException(
                "A retired agent cannot be assigned.",
                WorkforceErrorCodes.AgentRetired);
        }

        var now = _clock.GetUtcNow();
        var record = await _repository
            .CreateAssignmentAsync(
                new AgentAssignmentRecord(
                    WorkforceRules.NewAssignmentId(),
                    organizationId,
                    agentId,
                    targetKind,
                    targetId,
                    from,
                    to,
                    AgentAssignmentStatuses.Active,
                    actor,
                    now,
                    now,
                    1),
                cancellationToken)
            .ConfigureAwait(false);
        return new WorkforceChangeResult<AgentAssignmentRecord>(
            record,
            new WorkforceDomainEvent(
                "workforce.agent.assigned",
                organizationId,
                "agent_assignment",
                record.AgentAssignmentId,
                "assign",
                now,
                actor));
    }

    public async Task<WorkforceChangeResult<AgentAssignmentRecord>> EndAssignmentAsync(
        AgentAssignmentEnd end,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(end);
        var organizationId = WorkforceRules.RequireOrganizationId(end.OrganizationId);
        var assignmentId = WorkforceRules.RequireId(end.AgentAssignmentId, "agentAssignmentId");
        var effectiveTo = WorkforceRules.RequireDate(end.EffectiveTo, "effectiveTo");
        var actor = WorkforceRules.RequirePrincipalId(end.ActorPrincipalId);
        var expected = WorkforceRules.RequireRowVersion(end.ExpectedRowVersion);
        var existing = await _repository
            .GetAssignmentAsync(organizationId, assignmentId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Assignment '{assignmentId}' was not found.");
        if (existing.Status != AgentAssignmentStatuses.Active)
        {
            throw new WorkforceConflictException("The assignment is already closed.");
        }

        if (effectiveTo < existing.EffectiveFrom)
        {
            throw new WorkforceValidationException(
                "effectiveTo must not be earlier than effectiveFrom.");
        }

        var now = _clock.GetUtcNow();
        var updated = await _repository
            .EndAssignmentAsync(
                organizationId,
                assignmentId,
                effectiveTo,
                expected,
                now,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Assignment '{assignmentId}' was not found.");
        return new WorkforceChangeResult<AgentAssignmentRecord>(
            updated,
            new WorkforceDomainEvent(
                "workforce.agent.assignment_ended",
                organizationId,
                "agent_assignment",
                updated.AgentAssignmentId,
                "end_assignment",
                now,
                actor));
    }

    public Task<AgentDefinitionRecord?> GetDefinitionAsync(
        string organizationId,
        string definitionId,
        CancellationToken cancellationToken) =>
        _repository.GetDefinitionAsync(
            WorkforceRules.RequireOrganizationId(organizationId),
            WorkforceRules.RequireId(definitionId, "definitionId"),
            cancellationToken);

    public Task<IReadOnlyList<AgentDefinitionRecord>> ListDefinitionsAsync(
        string organizationId,
        CancellationToken cancellationToken) =>
        _repository.ListDefinitionsAsync(
            WorkforceRules.RequireOrganizationId(organizationId),
            cancellationToken);

    public Task<WorkforceAgentRecord?> GetAgentAsync(
        string organizationId,
        string agentId,
        CancellationToken cancellationToken) =>
        _repository.GetAgentAsync(
            WorkforceRules.RequireOrganizationId(organizationId),
            WorkforceRules.RequireId(agentId, "agentId"),
            cancellationToken);

    public Task<IReadOnlyList<WorkforceAgentRecord>> ListAgentsAsync(
        string organizationId,
        CancellationToken cancellationToken) =>
        _repository.ListAgentsAsync(
            WorkforceRules.RequireOrganizationId(organizationId),
            cancellationToken);

    public Task<IReadOnlyList<AgentCapabilityRecord>> ListCapabilitiesAsync(
        string organizationId,
        string agentId,
        CancellationToken cancellationToken) =>
        _repository.ListCapabilitiesAsync(
            WorkforceRules.RequireOrganizationId(organizationId),
            WorkforceRules.RequireId(agentId, "agentId"),
            cancellationToken);

    public Task<IReadOnlyList<AgentServiceBindingRecord>> ListBindingsAsync(
        string organizationId,
        string agentId,
        CancellationToken cancellationToken) =>
        _repository.ListBindingsAsync(
            WorkforceRules.RequireOrganizationId(organizationId),
            WorkforceRules.RequireId(agentId, "agentId"),
            cancellationToken);

    public Task<IReadOnlyList<AgentLifecycleEventRecord>> ListLifecycleEventsAsync(
        string organizationId,
        string agentId,
        CancellationToken cancellationToken) =>
        _repository.ListLifecycleEventsAsync(
            WorkforceRules.RequireOrganizationId(organizationId),
            WorkforceRules.RequireId(agentId, "agentId"),
            cancellationToken);

    public Task<IReadOnlyList<AgentAssignmentRecord>> ListAssignmentsAsync(
        string organizationId,
        string agentId,
        CancellationToken cancellationToken) =>
        _repository.ListAssignmentsAsync(
            WorkforceRules.RequireOrganizationId(organizationId),
            WorkforceRules.RequireId(agentId, "agentId"),
            cancellationToken);

    private async Task<WorkforceChangeResult<WorkforceAgentRecord>> TransitionAsync(
        AgentStateChange change,
        string lifecycle,
        string operationalStatus,
        string lifecycleEventType,
        string[] allowedFrom,
        string eventType,
        string action,
        CancellationToken cancellationToken,
        bool requireReason = false,
        bool retire = false)
    {
        ArgumentNullException.ThrowIfNull(change);
        var organizationId = WorkforceRules.RequireOrganizationId(change.OrganizationId);
        var agentId = WorkforceRules.RequireId(change.AgentId, "agentId");
        var actor = WorkforceRules.RequirePrincipalId(change.ActorPrincipalId);
        var expected = WorkforceRules.RequireRowVersion(change.ExpectedRowVersion);
        var reason = WorkforceRules.NormalizeText(
            change.Reason,
            "reason",
            WorkforceLimits.MaxReasonLength);
        if (requireReason && reason is null)
        {
            throw new WorkforceValidationException("reason is required.");
        }

        var existing = await RequireAgentAsync(organizationId, agentId, cancellationToken)
            .ConfigureAwait(false);
        if (!allowedFrom.Contains(existing.Lifecycle, StringComparer.Ordinal))
        {
            throw new WorkforceConflictException(
                $"Agent state '{existing.Lifecycle}' cannot transition to '{lifecycle}'.",
                WorkforceErrorCodes.AgentState);
        }

        var now = _clock.GetUtcNow();
        var lifecycleEvent = new AgentLifecycleEventRecord(
            WorkforceRules.NewLifecycleEventId(),
            organizationId,
            agentId,
            lifecycleEventType,
            reason,
            actor,
            now);
        var updated = await _repository
            .UpdateAgentStateAsync(
                organizationId,
                agentId,
                lifecycle,
                operationalStatus,
                lifecycle == AgentLifecycles.Suspended ? reason : null,
                existing.EffectiveFrom,
                retire ? now : existing.RetiredAt,
                existing.SupersededByAgentId,
                expected,
                now,
                lifecycleEvent,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Agent '{agentId}' was not found.");
        return new WorkforceChangeResult<WorkforceAgentRecord>(
            updated,
            new WorkforceDomainEvent(
                eventType,
                organizationId,
                "workforce_agent",
                updated.AgentId,
                action,
                now,
                actor,
                reason));
    }

    private async Task<WorkforceAgentRecord> RequireAgentAsync(
        string organizationId,
        string agentId,
        CancellationToken cancellationToken) =>
        await _repository
            .GetAgentAsync(organizationId, agentId, cancellationToken)
            .ConfigureAwait(false)
        ?? throw new WorkforceNotFoundException($"Agent '{agentId}' was not found.");
}
