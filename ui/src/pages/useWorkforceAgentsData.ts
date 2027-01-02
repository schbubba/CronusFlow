import { useCallback, useEffect, useRef, useState } from 'react';
import {
  api,
  type AgentCapability,
  type AgentDefinition,
  type AgentLifecycleEvent,
  type AgentServiceBinding,
  type ServiceIdentity,
  type WorkforceAgent,
} from '../api/client';
import { errorState, type ErrorState } from '../components/shared/Feedback';
import {
  beginRequest,
  cancelRequest,
  isRequestCurrent,
  settleRelations,
} from '../lib/relationLoad';
import {
  todayDate,
  useOrganizationForPage,
} from '../components/workforce/shared';
import type { AgentConfirmation } from './workforceAgentsModel';

export function useWorkforceAgentsData(organizationId: string) {
  const {
    selected: organization,
    loading: organizationLoading,
    loadError: organizationError,
    has,
  } = useOrganizationForPage(organizationId);
  const canRead = has('workforce.read');
  const canManage = has('workforce.manage');
  const canReadServiceIdentities = has('organization.service_identities.read');
  const alive = useRef(true);
  const detailRequestId = useRef(0);
  const loadRequestId = useRef(0);

  const [definitions, setDefinitions] = useState<AgentDefinition[]>([]);
  const [agents, setAgents] = useState<WorkforceAgent[]>([]);
  const [serviceIdentities, setServiceIdentities] = useState<ServiceIdentity[]>(
    [],
  );
  const [bindingsByAgent, setBindingsByAgent] = useState<
    Record<string, AgentServiceBinding[]>
  >({});
  const [bindingErrorsByAgent, setBindingErrorsByAgent] = useState<
    Record<string, ErrorState>
  >({});
  const [serviceIdentitiesError, setServiceIdentitiesError] =
    useState<ErrorState | null>(null);
  const [serviceIdentitiesReloadKey, setServiceIdentitiesReloadKey] =
    useState(0);
  const [loading, setLoading] = useState(false);
  const [loadError, setLoadError] = useState<ErrorState | null>(null);
  const [mutationError, setMutationError] = useState<ErrorState | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const [definitionKey, setDefinitionKey] = useState('');
  const [definitionName, setDefinitionName] = useState('');
  const [definitionPurpose, setDefinitionPurpose] = useState('');
  const [definitionVersion, setDefinitionVersion] = useState('1.0.0');
  const [provisionDefinitionId, setProvisionDefinitionId] = useState('');
  const [provisionDisplayName, setProvisionDisplayName] = useState('');
  const [provisionEffectiveFrom, setProvisionEffectiveFrom] = useState(todayDate());

  const [selectedAgentId, setSelectedAgentId] = useState<string | null>(null);
  const [capabilities, setCapabilities] = useState<AgentCapability[]>([]);
  const [lifecycleEvents, setLifecycleEvents] = useState<AgentLifecycleEvent[]>(
    [],
  );
  const [selectedBindings, setSelectedBindings] = useState<
    AgentServiceBinding[]
  >([]);
  const [detailsLoading, setDetailsLoading] = useState(false);
  const [detailsError, setDetailsError] = useState<ErrorState | null>(null);
  const [capabilityCode, setCapabilityCode] = useState('');
  const [bindingServiceIdentityId, setBindingServiceIdentityId] = useState('');
  const [bindingRole, setBindingRole] = useState('execution');
  const [lifecycleReason, setLifecycleReason] = useState('');
  const [replacementSuccessorId, setReplacementSuccessorId] = useState('');
  const [confirmation, setConfirmation] = useState<AgentConfirmation | null>(
    null,
  );

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  useEffect(() => {
    cancelRequest(detailRequestId);
    cancelRequest(loadRequestId);
    setLoading(false);
    setDefinitions([]);
    setAgents([]);
    setBindingsByAgent({});
    setBindingErrorsByAgent({});
    setServiceIdentitiesError(null);
    setSelectedAgentId(null);
    setMutationError(null);
    setNotice(null);
    setDetailsError(null);
    setDetailsLoading(false);
  }, [organizationId]);

  const loadAll = useCallback(async () => {
    if (!canRead) {
      return;
    }
    const requestId = beginRequest(loadRequestId);
    setLoading(true);
    setLoadError(null);
    try {
      const [definitionResult, agentResult] = await Promise.all([
        api.agentDefinitions(organizationId),
        api.workforceAgents(organizationId),
      ]);
      if (!isRequestCurrent(alive, loadRequestId, requestId)) {
        return;
      }
      const bindingLoad = await settleRelations(
        agentResult.agents,
        async (agent) => {
          const result = await api.agentServiceBindings(
            organizationId,
            agent.agentId,
          );
          return result.serviceBindings;
        },
        (agent) => agent.agentId,
      );
      if (!isRequestCurrent(alive, loadRequestId, requestId)) {
        return;
      }
      const bindingEntries: [string, AgentServiceBinding[]][] =
        bindingLoad.entries.map(({ item, value }) => [item.agentId, value]);
      const bindingErrors: Record<string, ErrorState> = {};
      for (const [agentId, reason] of Object.entries(bindingLoad.errorsById)) {
        bindingErrors[agentId] = errorState(reason);
      }
      setDefinitions(definitionResult.agentDefinitions);
      setAgents(agentResult.agents);
      setProvisionDefinitionId((current) => {
        if (
          current &&
          definitionResult.agentDefinitions.some(
            (item) => item.definitionId === current && item.status === 'published',
          )
        ) {
          return current;
        }
        return (
          definitionResult.agentDefinitions.find(
            (item) => item.status === 'published',
          )?.definitionId ?? ''
        );
      });
      setBindingsByAgent(Object.fromEntries(bindingEntries));
      setBindingErrorsByAgent(bindingErrors);
    } catch (cause) {
      if (isRequestCurrent(alive, loadRequestId, requestId)) {
        setLoadError(errorState(cause));
      }
    } finally {
      if (isRequestCurrent(alive, loadRequestId, requestId)) {
        setLoading(false);
      }
    }
  }, [canRead, organizationId]);

  useEffect(() => {
    void loadAll();
  }, [loadAll]);

  useEffect(() => {
    if (!canReadServiceIdentities || !canRead) {
      setServiceIdentities([]);
      setServiceIdentitiesError(null);
      return;
    }
    let active = true;
    setServiceIdentitiesError(null);
    api
      .serviceIdentities(organizationId)
      .then((list) => {
        if (active) {
          setServiceIdentities(list);
        }
      })
      .catch((cause: unknown) => {
        if (active) {
          setServiceIdentities([]);
          setServiceIdentitiesError(errorState(cause));
        }
      });
    return () => {
      active = false;
    };
  }, [
    canRead,
    canReadServiceIdentities,
    organizationId,
    serviceIdentitiesReloadKey,
  ]);

  const selectedAgent =
    agents.find((agent) => agent.agentId === selectedAgentId) ?? null;

  const loadAgentDetails = useCallback(
    async (agentId: string) => {
      if (!organizationId) {
        return;
      }
      const requestId = beginRequest(detailRequestId);
      setDetailsLoading(true);
      setDetailsError(null);
      setCapabilities([]);
      setLifecycleEvents([]);
      setSelectedBindings([]);
      try {
        const [capabilityResult, eventResult, bindingResult] =
          await Promise.all([
            api.agentCapabilities(organizationId, agentId),
            api.agentLifecycleEvents(organizationId, agentId),
            api.agentServiceBindings(organizationId, agentId),
          ]);
        if (isRequestCurrent(alive, detailRequestId, requestId)) {
          setCapabilities(capabilityResult.capabilities);
          setLifecycleEvents(eventResult.lifecycleEvents);
          setSelectedBindings(bindingResult.serviceBindings);
          setBindingsByAgent((current) => ({
            ...current,
            [agentId]: bindingResult.serviceBindings,
          }));
          setBindingErrorsByAgent((current) => {
            if (!(agentId in current)) {
              return current;
            }
            const next = { ...current };
            delete next[agentId];
            return next;
          });
        }
      } catch (cause) {
        if (isRequestCurrent(alive, detailRequestId, requestId)) {
          setDetailsError(errorState(cause));
        }
      } finally {
        if (isRequestCurrent(alive, detailRequestId, requestId)) {
          setDetailsLoading(false);
        }
      }
    },
    [organizationId],
  );

  useEffect(() => {
    if (selectedAgentId) {
      setCapabilityCode('');
      setLifecycleReason('');
      setReplacementSuccessorId('');
      setConfirmation(null);
      setBindingServiceIdentityId(
        serviceIdentities.find((identity) => identity.status === 'active')
          ?.serviceIdentityId ?? '',
      );
      void loadAgentDetails(selectedAgentId);
    } else {
      cancelRequest(detailRequestId);
      setDetailsLoading(false);
      setDetailsError(null);
      setCapabilities([]);
      setLifecycleEvents([]);
      setSelectedBindings([]);
    }
  }, [loadAgentDetails, selectedAgentId, serviceIdentities]);

  const publishedDefinitions = definitions.filter(
    (definition) => definition.status === 'published',
  );
  const bindingsError = Object.values(bindingErrorsByAgent)[0] ?? null;
  const activeIdentityId =
    serviceIdentities.find(
      (identity) =>
        identity.serviceIdentityId === bindingServiceIdentityId &&
        identity.status === 'active',
    )?.serviceIdentityId ?? '';
  return {
    organizationId,
    organization,
    organizationLoading,
    organizationError,
    canRead,
    canManage,
    canReadServiceIdentities,
    alive,
    definitions,
    setDefinitions,
    agents,
    setAgents,
    serviceIdentities,
    bindingsByAgent,
    bindingErrorsByAgent,
    serviceIdentitiesError,
    setServiceIdentitiesReloadKey,
    loading,
    loadError,
    mutationError,
    setMutationError,
    notice,
    setNotice,
    busy,
    setBusy,
    definitionKey,
    setDefinitionKey,
    definitionName,
    setDefinitionName,
    definitionPurpose,
    setDefinitionPurpose,
    definitionVersion,
    setDefinitionVersion,
    provisionDefinitionId,
    setProvisionDefinitionId,
    provisionDisplayName,
    setProvisionDisplayName,
    provisionEffectiveFrom,
    setProvisionEffectiveFrom,
    selectedAgentId,
    setSelectedAgentId,
    selectedAgent,
    capabilities,
    lifecycleEvents,
    selectedBindings,
    detailsLoading,
    detailsError,
    capabilityCode,
    setCapabilityCode,
    bindingServiceIdentityId,
    setBindingServiceIdentityId,
    bindingRole,
    setBindingRole,
    lifecycleReason,
    setLifecycleReason,
    replacementSuccessorId,
    setReplacementSuccessorId,
    confirmation,
    setConfirmation,
    loadAll,
    loadAgentDetails,
    publishedDefinitions,
    bindingsError,
    activeIdentityId,
  };
}

export type WorkforceAgentsData = ReturnType<typeof useWorkforceAgentsData>;
