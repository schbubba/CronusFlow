import { request } from './http';
import { orgPath, type FailureFree } from './workforceApi.helpers';
import type {
  AgentCapability,
  AgentDefinition,
  AgentLifecycleEvent,
  AgentServiceBinding,
  WorkforceAgent,
} from './workforceApi.types';

export const workforceAgentsApi = {
  agentDefinitions: (organizationId: string) =>
    request<FailureFree & { agentDefinitions: AgentDefinition[] }>(
      `${orgPath(organizationId)}/workforce/agent-definitions`,
    ),

  createAgentDefinition: (
    organizationId: string,
    body: { key: string; name: string; purpose?: string | null; definitionVersion: string },
  ) =>
    request<AgentDefinition>(
      `${orgPath(organizationId)}/workforce/agent-definitions`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  transitionAgentDefinition: (
    organizationId: string,
    definitionId: string,
    action: 'publish' | 'deprecate',
    body: { expectedRowVersion: number },
  ) =>
    request<AgentDefinition>(
      `${orgPath(organizationId)}/workforce/agent-definitions/${encodeURIComponent(definitionId)}/${action}`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  workforceAgents: (organizationId: string) =>
    request<FailureFree & { agents: WorkforceAgent[] }>(
      `${orgPath(organizationId)}/workforce/agents`,
    ),

  createWorkforceAgent: (
    organizationId: string,
    body: {
      definitionId: string;
      displayName: string;
      effectiveFrom?: string | null;
      agentId?: string | null;
    },
  ) =>
    request<WorkforceAgent>(`${orgPath(organizationId)}/workforce/agents`, {
      method: 'POST',
      body: JSON.stringify(body),
    }),

  transitionAgent: (
    organizationId: string,
    agentId: string,
    action: 'activate' | 'suspend' | 'resume' | 'retire',
    body: { expectedRowVersion: number; reason?: string | null },
  ) =>
    request<WorkforceAgent>(
      `${orgPath(organizationId)}/workforce/agents/${encodeURIComponent(agentId)}/${action}`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  replaceAgent: (
    organizationId: string,
    agentId: string,
    body: { successorAgentId: string; expectedRowVersion: number; reason?: string | null },
  ) =>
    request<WorkforceAgent>(
      `${orgPath(organizationId)}/workforce/agents/${encodeURIComponent(agentId)}/replace`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  agentLifecycleEvents: (organizationId: string, agentId: string) =>
    request<FailureFree & { agentId?: string; lifecycleEvents: AgentLifecycleEvent[] }>(
      `${orgPath(organizationId)}/workforce/agents/${encodeURIComponent(agentId)}/lifecycle-events`,
    ),

  agentCapabilities: (organizationId: string, agentId: string) =>
    request<FailureFree & { agentId?: string; capabilities: AgentCapability[] }>(
      `${orgPath(organizationId)}/workforce/agents/${encodeURIComponent(agentId)}/capabilities`,
    ),

  addAgentCapability: (
    organizationId: string,
    agentId: string,
    body: { capabilityCode: string },
  ) =>
    request<AgentCapability>(
      `${orgPath(organizationId)}/workforce/agents/${encodeURIComponent(agentId)}/capabilities`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  removeAgentCapability: (
    organizationId: string,
    agentId: string,
    capabilityCode: string,
  ) =>
    request<void>(
      `${orgPath(organizationId)}/workforce/agents/${encodeURIComponent(agentId)}/capabilities/${encodeURIComponent(capabilityCode)}`,
      { method: 'DELETE' },
    ),

  agentServiceBindings: (organizationId: string, agentId: string) =>
    request<FailureFree & { agentId?: string; serviceBindings: AgentServiceBinding[] }>(
      `${orgPath(organizationId)}/workforce/agents/${encodeURIComponent(agentId)}/service-bindings`,
    ),

  bindAgentServiceIdentity: (
    organizationId: string,
    agentId: string,
    body: { serviceIdentityId: string; bindingRole: string },
  ) =>
    request<AgentServiceBinding>(
      `${orgPath(organizationId)}/workforce/agents/${encodeURIComponent(agentId)}/service-bindings`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  unbindAgentServiceIdentity: (
    organizationId: string,
    agentId: string,
    bindingId: string,
  ) =>
    request<void>(
      `${orgPath(organizationId)}/workforce/agents/${encodeURIComponent(agentId)}/service-bindings/${encodeURIComponent(bindingId)}`,
      { method: 'DELETE' },
    ),
};
