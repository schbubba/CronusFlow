import type { FormEvent } from 'react';
import {
  api,
  type AgentCapability,
  type AgentDefinition,
  type AgentServiceBinding,
  type WorkforceAgent,
} from '../api/client';
import { errorState } from '../components/shared/Feedback';
import type { WorkforceAgentsData } from './useWorkforceAgentsData';

export function useWorkforceAgentActions(data: WorkforceAgentsData) {
  const {
    organizationId,
    alive,
    setBusy,
    setMutationError,
    setNotice,
    setAgents,
    setDefinitions,
    loadAll,
    loadAgentDetails,
    definitionKey,
    definitionName,
    definitionPurpose,
    definitionVersion,
    setDefinitionKey,
    setDefinitionName,
    setDefinitionPurpose,
    provisionDefinitionId,
    provisionDisplayName,
    provisionEffectiveFrom,
    setProvisionDisplayName,
    setSelectedAgentId,
    selectedAgent,
    lifecycleReason,
    setLifecycleReason,
    setReplacementSuccessorId,
    capabilityCode,
    setCapabilityCode,
    bindingServiceIdentityId,
    bindingRole,
  } = data;

  const replaceAgent = (updated: WorkforceAgent) => {
    setAgents((current) =>
      current.map((item) =>
        item.agentId === updated.agentId ? updated : item,
      ),
    );
  };

  const runAction = async (
    action: () => Promise<void>,
    successNotice: string,
  ) => {
    setBusy(true);
    setMutationError(null);
    setNotice(null);
    try {
      await action();
      if (alive.current) {
        setNotice(successNotice);
      }
    } catch (cause) {
      if (alive.current) {
        setMutationError(errorState(cause));
      }
    } finally {
      if (alive.current) {
        setBusy(false);
      }
    }
  };

  const createDefinition = async (event: FormEvent) => {
    event.preventDefault();
    await runAction(async () => {
      await api.createAgentDefinition(organizationId, {
        key: definitionKey.trim(),
        name: definitionName.trim(),
        purpose: definitionPurpose.trim(),
        definitionVersion: definitionVersion.trim(),
      });
      setDefinitionKey('');
      setDefinitionName('');
      setDefinitionPurpose('');
      await loadAll();
    }, 'Agent definition created.');
  };

  const transitionDefinition = async (
    definition: AgentDefinition,
    action: 'publish' | 'deprecate',
  ) => {
    await runAction(async () => {
      const updated = await api.transitionAgentDefinition(
        organizationId,
        definition.definitionId,
        action,
        { expectedRowVersion: definition.rowVersion },
      );
      setDefinitions((current) =>
        current.map((item) =>
          item.definitionId === updated.definitionId ? updated : item,
        ),
      );
    }, action === 'publish' ? 'Definition published.' : 'Definition deprecated.');
  };

  const provisionAgent = async (event: FormEvent) => {
    event.preventDefault();
    await runAction(async () => {
      const created = await api.createWorkforceAgent(organizationId, {
        definitionId: provisionDefinitionId,
        displayName: provisionDisplayName.trim(),
        effectiveFrom: provisionEffectiveFrom || null,
      });
      setProvisionDisplayName('');
      await loadAll();
      if (alive.current) {
        setSelectedAgentId(created.agentId);
      }
    }, 'Agent provisioned.');
  };

  const transitionAgent = async (
    agent: WorkforceAgent,
    action: 'activate' | 'suspend' | 'resume' | 'retire',
  ) => {
    await runAction(async () => {
      const updated = await api.transitionAgent(
        organizationId,
        agent.agentId,
        action,
        {
          expectedRowVersion: agent.rowVersion,
          reason: lifecycleReason.trim() || null,
        },
      );
      replaceAgent(updated);
      setLifecycleReason('');
      await loadAgentDetails(updated.agentId);
    }, `Agent ${{ activate: 'activated', suspend: 'suspended', resume: 'resumed', retire: 'retired' }[action]}.`);
  };

  const replaceAgentWithSuccessor = async (
    agent: WorkforceAgent,
    successorId: string,
  ) => {
    await runAction(async () => {
      await api.replaceAgent(organizationId, agent.agentId, {
        successorAgentId: successorId,
        expectedRowVersion: agent.rowVersion,
        reason: lifecycleReason.trim() || null,
      });
      setLifecycleReason('');
      setReplacementSuccessorId('');
      await loadAll();
      await loadAgentDetails(agent.agentId);
    }, 'Agent replaced.');
  };

  const addCapability = async (event: FormEvent) => {
    event.preventDefault();
    if (!selectedAgent) {
      return;
    }
    await runAction(async () => {
      await api.addAgentCapability(organizationId, selectedAgent.agentId, {
        capabilityCode: capabilityCode.trim(),
      });
      setCapabilityCode('');
      await loadAgentDetails(selectedAgent.agentId);
    }, 'Capability added.');
  };

  const removeCapability = async (capability: AgentCapability) => {
    if (!selectedAgent) {
      return;
    }
    await runAction(async () => {
      await api.removeAgentCapability(
        organizationId,
        selectedAgent.agentId,
        capability.capabilityCode,
      );
      await loadAgentDetails(selectedAgent.agentId);
    }, 'Capability removed.');
  };

  const bindServiceIdentity = async (event: FormEvent) => {
    event.preventDefault();
    if (!selectedAgent) {
      return;
    }
    await runAction(async () => {
      await api.bindAgentServiceIdentity(
        organizationId,
        selectedAgent.agentId,
        {
          serviceIdentityId: bindingServiceIdentityId.trim(),
          bindingRole,
        },
      );
      await loadAgentDetails(selectedAgent.agentId);
    }, 'Service identity bound.');
  };

  const unbindServiceIdentity = async (binding: AgentServiceBinding) => {
    if (!selectedAgent) {
      return;
    }
    await runAction(async () => {
      await api.unbindAgentServiceIdentity(
        organizationId,
        selectedAgent.agentId,
        binding.bindingId,
      );
      await loadAgentDetails(selectedAgent.agentId);
    }, 'Service identity unbound.');
  };

  return {
    createDefinition,
    transitionDefinition,
    provisionAgent,
    transitionAgent,
    replaceAgentWithSuccessor,
    addCapability,
    removeCapability,
    bindServiceIdentity,
    unbindServiceIdentity,
  };
}
