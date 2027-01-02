namespace CronusFlow.Workforce;

public sealed partial class WorkforceAgentService
{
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
}
