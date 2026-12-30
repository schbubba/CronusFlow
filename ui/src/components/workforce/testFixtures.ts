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

export const timestamp = '2026-12-30T09:00:00Z';

export const fullWorkforcePermissions = [
  'organization.read',
  'organization.members.read',
  'organization.service_identities.read',
  'organization.structure.read',
  'organization.structure.manage',
  'workforce.read',
  'workforce.manage',
  'governance.manage',
];

export function testOrganization(
  permissions: string[] = fullWorkforcePermissions,
) {
  return {
    organizationId: 'org_alpha',
    name: 'Alpha Organization',
    description: 'Test organization',
    ownerUserId: 'u_owner',
    status: 'active',
    parentOrganizationId: null,
    parent: null,
    isActive: true,
    roles: ['owner'],
    permissions,
    createdAt: timestamp,
    updatedAt: timestamp,
  };
}

export function buildAgentDefinition(
  overrides: Partial<AgentDefinition> = {},
): AgentDefinition {
  return {
    definitionId: 'def_1',
    organizationId: 'org_alpha',
    key: 'support',
    name: 'Support agent',
    purpose: 'Answer support questions',
    definitionVersion: '1.0.0',
    status: 'published',
    createdAt: timestamp,
    updatedAt: timestamp,
    rowVersion: 2,
    ...overrides,
  };
}

export function buildAgent(
  agentId: string,
  displayName: string,
  overrides: Partial<WorkforceAgent> = {},
): WorkforceAgent {
  return {
    agentId,
    organizationId: 'org_alpha',
    definitionId: 'def_1',
    displayName,
    lifecycle: 'active',
    configurationRevision: 1,
    operationalStatus: 'available',
    suspendedReason: null,
    effectiveFrom: '2026-01-01',
    retiredAt: null,
    supersededByAgentId: null,
    createdAt: timestamp,
    updatedAt: timestamp,
    rowVersion: 3,
    ...overrides,
  };
}

export function buildBinding(
  bindingId: string,
  agentId: string,
  serviceIdentityId: string,
  overrides: Partial<AgentServiceBinding> = {},
): AgentServiceBinding {
  return {
    bindingId,
    organizationId: 'org_alpha',
    agentId,
    serviceIdentityId,
    bindingRole: 'execution',
    boundAt: timestamp,
    unboundAt: null,
    boundBy: 'u_owner',
    ...overrides,
  };
}

export function buildCapability(
  capabilityId: string,
  agentId: string,
  capabilityCode: string,
  overrides: Partial<AgentCapability> = {},
): AgentCapability {
  return {
    capabilityId,
    organizationId: 'org_alpha',
    agentId,
    capabilityCode,
    createdAt: timestamp,
    ...overrides,
  };
}

export function buildLifecycleEvent(
  eventId: string,
  agentId: string,
  eventType: string,
  overrides: Partial<AgentLifecycleEvent> = {},
): AgentLifecycleEvent {
  return {
    eventId,
    organizationId: 'org_alpha',
    agentId,
    eventType,
    reason: null,
    actorPrincipalId: 'u_owner',
    occurredAt: timestamp,
    ...overrides,
  };
}

export function buildServiceIdentity(
  serviceIdentityId: string,
  name: string,
  overrides: Partial<ServiceIdentity> = {},
): ServiceIdentity {
  return {
    serviceIdentityId,
    organizationId: 'org_alpha',
    name,
    status: 'active',
    roles: [],
    tokens: [],
    createdAt: timestamp,
    updatedAt: timestamp,
    ...overrides,
  };
}

export function buildUnit(
  unitId: string,
  name: string,
  overrides: Partial<OrganizationUnitTreeNode> = {},
): OrganizationUnitTreeNode {
  return {
    unitId,
    organizationId: 'org_alpha',
    parentUnitId: null,
    unitType: 'department',
    name,
    code: 'OPS',
    description: null,
    status: 'active',
    effectiveFrom: '2026-01-01',
    effectiveTo: null,
    sourceTemplateVersionId: null,
    sourceTemplateElementKey: null,
    createdAt: timestamp,
    updatedAt: timestamp,
    rowVersion: 1,
    children: [],
    ...overrides,
  };
}

export function buildJobDefinition(
  overrides: Partial<JobDefinition> = {},
): JobDefinition {
  return {
    jobDefinitionId: 'jd_1',
    organizationId: 'org_alpha',
    code: 'ENG',
    jobFamily: 'Engineering',
    status: 'active',
    createdAt: timestamp,
    updatedAt: timestamp,
    rowVersion: 1,
    ...overrides,
  };
}

export function buildJobVersion(
  overrides: Partial<JobVersion> = {},
): JobVersion {
  return {
    jobVersionId: 'jv_1',
    jobDefinitionId: 'jd_1',
    organizationId: 'org_alpha',
    versionNo: 1,
    title: 'Engineer',
    level: 'Senior',
    summary: null,
    qualifications: null,
    effectiveFrom: '2026-01-01',
    effectiveTo: null,
    status: 'active',
    createdAt: timestamp,
    updatedAt: timestamp,
    rowVersion: 2,
    duties: [],
    ...overrides,
  };
}

export function buildPosition(
  positionId: string,
  code: string,
  title: string,
  overrides: Partial<Position> = {},
): Position {
  return {
    positionId,
    organizationId: 'org_alpha',
    unitId: 'unit_ops',
    jobDefinitionId: 'jd_1',
    jobVersionId: 'jv_1',
    code,
    titleOverride: title,
    levelOverride: null,
    headcount: 1,
    engagementTypesAllowed: null,
    status: 'active',
    effectiveFrom: '2026-01-01',
    effectiveTo: null,
    closedAt: null,
    supersedesPositionId: null,
    sourceTemplateVersionId: null,
    sourceTemplateElementKey: null,
    createdAt: timestamp,
    updatedAt: timestamp,
    rowVersion: 1,
    ...overrides,
  };
}

export function buildVacancy(
  positionId: string,
  overrides: Partial<PositionVacancy> = {},
): PositionVacancy {
  return {
    positionId,
    organizationId: 'org_alpha',
    unitId: 'unit_ops',
    asOfDate: '2026-12-30',
    headcount: 1,
    coveringCount: 1,
    vacant: false,
    ...overrides,
  };
}

export function buildReportingLine(
  overrides: Partial<ReportingLine> = {},
): ReportingLine {
  return {
    reportingLineId: 'rl_1',
    organizationId: 'org_alpha',
    reportsKind: 'human',
    reportsHumanMemberId: 'mem_1',
    reportsAgentId: null,
    managerKind: 'position',
    managerHumanMemberId: null,
    managerAgentId: null,
    managerPositionId: 'pos_1',
    relationshipType: 'administrative',
    effectiveFrom: '2026-01-01',
    effectiveTo: null,
    notes: null,
    createdAt: timestamp,
    updatedAt: timestamp,
    rowVersion: 1,
    ...overrides,
  };
}

export function buildMember(
  memberId: string,
  givenName: string,
  familyName: string,
  overrides: Partial<WorkforceMember> = {},
): WorkforceMember {
  return {
    memberId,
    organizationId: 'org_alpha',
    userId: null,
    givenName,
    familyName,
    displayName: null,
    status: 'active',
    primaryEngagementType: 'employee',
    employmentStartDate: '2026-01-01',
    employmentEndDate: null,
    createdAt: timestamp,
    updatedAt: timestamp,
    rowVersion: 1,
    ...overrides,
  };
}

export function buildAssignment(
  assignmentId: string,
  positionId: string,
  overrides: Partial<PositionAssignment> = {},
): PositionAssignment {
  return {
    assignmentId,
    organizationId: 'org_alpha',
    positionId,
    holderKind: 'human',
    humanMemberId: 'mem_1',
    agentId: null,
    assignmentType: 'primary',
    startDate: '2026-01-01',
    endDate: null,
    status: 'active',
    source: 'direct',
    assignedByPrincipalId: 'u_owner',
    notes: null,
    createdAt: timestamp,
    updatedAt: timestamp,
    rowVersion: 1,
    ...overrides,
  };
}

export function buildPositionReporting(
  positionReportingId: string,
  positionId: string,
  reportsToPositionId: string,
  overrides: Partial<PositionReportingRelationship> = {},
): PositionReportingRelationship {
  return {
    positionReportingId,
    organizationId: 'org_alpha',
    positionId,
    reportsToPositionId,
    relationshipType: 'administrative',
    effectiveFrom: '2026-01-01',
    effectiveTo: null,
    createdAt: timestamp,
    rowVersion: 1,
    ...overrides,
  };
}
