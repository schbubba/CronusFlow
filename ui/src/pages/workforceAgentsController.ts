import { useWorkforceAgentActions } from './useWorkforceAgentActions';
import { useWorkforceAgentsData } from './useWorkforceAgentsData';

export function useWorkforceAgentsController(organizationId: string) {
  const data = useWorkforceAgentsData(organizationId);
  const actions = useWorkforceAgentActions(data);
  return { ...data, ...actions };
}

export type WorkforceAgentsController = ReturnType<
  typeof useWorkforceAgentsController
>;
