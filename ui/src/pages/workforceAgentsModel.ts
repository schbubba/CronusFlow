import type { WorkforceAgent } from '../api/client';

export const bindingRoles = ['execution', 'reporting', 'other'] as const;

export type AgentConfirmation =
  | { kind: 'retire'; agent: WorkforceAgent }
  | {
      kind: 'replace';
      agent: WorkforceAgent;
      successorId: string;
      successorName: string;
    };
