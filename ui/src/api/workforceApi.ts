import { workforceMembersApi } from './workforceApi.members';
import { workforceAgentsApi } from './workforceApi.agents';
import { workforceJobsPositionsApi } from './workforceApi.jobsPositions';
import { workforceGovernanceApi } from './workforceApi.governance';

export * from './workforceApi.types';

export const workforceApi = {
  ...workforceMembersApi,
  ...workforceAgentsApi,
  ...workforceJobsPositionsApi,
  ...workforceGovernanceApi,
};
