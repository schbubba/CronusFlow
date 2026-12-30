import { vi } from 'vitest';
import { reply } from '../../test/reply';
import type { OrganizationUnitTreeNode, ServiceIdentity } from '../../api/types';
import type {
  AgentCapability,
  AgentDefinition,
  AgentLifecycleEvent,
  AgentServiceBinding,
  JobDefinition,
  JobVersion,
  Position,
  PositionAssignment,
  PositionReportingRelationship,
  PositionVacancy,
  ReportingLine,
  WorkforceAgent,
  WorkforceMember,
} from '../../api/workforceApi';
import { testOrganization } from './testFixtures';

export interface WorkforceRouteRequest {
  url: string;
  base: string;
  method: string;
  init?: RequestInit;
}

export type WorkforceRouteHandler = (
  request: WorkforceRouteRequest,
) => Promise<Response> | undefined;

export interface WorkforceAgentsMockOptions {
  definitions?: AgentDefinition[];
  agents?: WorkforceAgent[];
  serviceIdentities?: ServiceIdentity[];
  bindingsByAgent?: Record<string, AgentServiceBinding[]>;
  capabilitiesByAgent?: Record<string, AgentCapability[]>;
  lifecycleEventsByAgent?: Record<string, AgentLifecycleEvent[]>;
  handle?: WorkforceRouteHandler;
}

export function createWorkforceAgentsFetchMock(
  options: WorkforceAgentsMockOptions = {},
) {
  const {
    definitions = [],
    agents = [],
    serviceIdentities = [],
    bindingsByAgent = {},
    capabilitiesByAgent = {},
    lifecycleEventsByAgent = {},
    handle,
  } = options;
  return vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    const base = url.split('?')[0];
    const method = init?.method ?? 'GET';
    const custom = handle?.({ url, base, method, init });
    if (custom) {
      return custom;
    }
    if (base === '/api/organizations' && method === 'GET') {
      return Promise.resolve(reply([testOrganization()]));
    }
    if (
      base === '/api/organizations/org_alpha/service-identities' &&
      method === 'GET'
    ) {
      return Promise.resolve(reply(serviceIdentities));
    }
    if (
      base === '/api/organizations/org_alpha/workforce/agent-definitions' &&
      method === 'GET'
    ) {
      return Promise.resolve(
        reply({ organizationId: 'org_alpha', agentDefinitions: definitions }),
      );
    }
    if (
      base === '/api/organizations/org_alpha/workforce/agents' &&
      method === 'GET'
    ) {
      return Promise.resolve(reply({ organizationId: 'org_alpha', agents }));
    }
    const agentResource =
      /^\/api\/organizations\/org_alpha\/workforce\/agents\/([^/]+)\/(capabilities|lifecycle-events|service-bindings)$/.exec(
        base,
      );
    if (agentResource && method === 'GET') {
      const agentId = decodeURIComponent(agentResource[1]);
      if (agentResource[2] === 'capabilities') {
        return Promise.resolve(
          reply({
            organizationId: 'org_alpha',
            capabilities: capabilitiesByAgent[agentId] ?? [],
          }),
        );
      }
      if (agentResource[2] === 'lifecycle-events') {
        return Promise.resolve(
          reply({
            organizationId: 'org_alpha',
            lifecycleEvents: lifecycleEventsByAgent[agentId] ?? [],
          }),
        );
      }
      return Promise.resolve(
        reply({
          organizationId: 'org_alpha',
          serviceBindings: bindingsByAgent[agentId] ?? [],
        }),
      );
    }
    return Promise.resolve(reply({ error: 'not found' }, 404));
  });
}

export interface WorkforcePositionsMockOptions {
  units?: OrganizationUnitTreeNode[];
  jobDefinitions?: JobDefinition[];
  versionsByDefinition?: Record<string, JobVersion[]>;
  positions?: Position[];
  vacancies?: PositionVacancy[];
  reportingLines?: ReportingLine[];
  members?: WorkforceMember[];
  assignmentsByPosition?: Record<string, PositionAssignment[]>;
  reportingByPosition?: Record<string, PositionReportingRelationship[]>;
  handle?: WorkforceRouteHandler;
}

export function createWorkforcePositionsFetchMock(
  options: WorkforcePositionsMockOptions = {},
) {
  const {
    units = [],
    jobDefinitions = [],
    versionsByDefinition = {},
    positions = [],
    vacancies = [],
    reportingLines = [],
    members = [],
    assignmentsByPosition = {},
    reportingByPosition = {},
    handle,
  } = options;
  return vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    const base = url.split('?')[0];
    const method = init?.method ?? 'GET';
    const custom = handle?.({ url, base, method, init });
    if (custom) {
      return custom;
    }
    if (base === '/api/organizations' && method === 'GET') {
      return Promise.resolve(reply([testOrganization()]));
    }
    if (
      base === '/api/organizations/org_alpha/units/tree' &&
      method === 'GET'
    ) {
      return Promise.resolve(reply({ organizationId: 'org_alpha', tree: units }));
    }
    if (
      base === '/api/organizations/org_alpha/workforce/job-definitions' &&
      method === 'GET'
    ) {
      return Promise.resolve(
        reply({ organizationId: 'org_alpha', jobDefinitions }),
      );
    }
    const versionsMatch =
      /^\/api\/organizations\/org_alpha\/workforce\/job-definitions\/([^/]+)\/versions$/.exec(
        base,
      );
    if (versionsMatch && method === 'GET') {
      const jobDefinitionId = decodeURIComponent(versionsMatch[1]);
      return Promise.resolve(
        reply({
          organizationId: 'org_alpha',
          versions: versionsByDefinition[jobDefinitionId] ?? [],
        }),
      );
    }
    if (
      base === '/api/organizations/org_alpha/workforce/positions' &&
      method === 'GET'
    ) {
      return Promise.resolve(reply({ organizationId: 'org_alpha', positions }));
    }
    if (
      base === '/api/organizations/org_alpha/workforce/positions/vacancies' &&
      method === 'GET'
    ) {
      return Promise.resolve(
        reply({
          organizationId: 'org_alpha',
          asOf: '2026-12-30',
          vacancies,
        }),
      );
    }
    if (
      base === '/api/organizations/org_alpha/workforce/reporting-lines' &&
      method === 'GET'
    ) {
      return Promise.resolve(
        reply({ organizationId: 'org_alpha', reportingLines }),
      );
    }
    if (
      base === '/api/organizations/org_alpha/workforce/members' &&
      method === 'GET'
    ) {
      return Promise.resolve(reply({ organizationId: 'org_alpha', members }));
    }
    if (
      base === '/api/organizations/org_alpha/workforce/agents' &&
      method === 'GET'
    ) {
      return Promise.resolve(
        reply({ organizationId: 'org_alpha', agents: [] }),
      );
    }
    const positionResource =
      /^\/api\/organizations\/org_alpha\/workforce\/positions\/([^/]+)\/(assignments|reporting-relationships)$/.exec(
        base,
      );
    if (positionResource && method === 'GET') {
      const positionId = decodeURIComponent(positionResource[1]);
      if (positionResource[2] === 'assignments') {
        return Promise.resolve(
          reply({
            organizationId: 'org_alpha',
            assignments: assignmentsByPosition[positionId] ?? [],
          }),
        );
      }
      return Promise.resolve(
        reply({
          organizationId: 'org_alpha',
          reportingRelationships: reportingByPosition[positionId] ?? [],
        }),
      );
    }
    return Promise.resolve(reply({ error: 'not found' }, 404));
  });
}
