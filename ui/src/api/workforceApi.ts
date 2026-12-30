import { request } from './http';

const orgPath = (organizationId: string) =>
  `/api/organizations/${encodeURIComponent(organizationId)}`;

const query = (params: Record<string, string | boolean | undefined | null>) => {
  const search = new URLSearchParams();
  for (const [key, value] of Object.entries(params)) {
    if (value !== undefined && value !== null && value !== '') {
      search.set(key, String(value));
    }
  }
  const text = search.toString();
  return text ? `?${text}` : '';
};

export interface WorkforceMember {
  memberId: string;
  organizationId: string;
  userId: string | null;
  givenName: string;
  familyName: string | null;
  displayName: string | null;
  status: string;
  primaryEngagementType: string | null;
  employmentStartDate: string | null;
  employmentEndDate: string | null;
  createdAt: string;
  updatedAt: string;
  rowVersion: number;
}

export interface MemberEngagement {
  engagementId: string;
  organizationId: string;
  memberId: string;
  engagementType: string;
  status: string;
  startDate: string;
  endDate: string | null;
  jobTitleText: string | null;
  reasonForEnding: string | null;
  createdAt: string;
  updatedAt: string;
  rowVersion: number;
}

export interface MemberContact {
  contactPointId: string;
  organizationId: string;
  memberId: string;
  kind: string;
  value: string;
  isPrimary: boolean;
  createdAt: string;
  updatedAt: string;
}

export interface AgentDefinition {
  definitionId: string;
  organizationId: string;
  key: string;
  name: string;
  purpose: string | null;
  definitionVersion: string;
  status: string;
  createdAt: string;
  updatedAt: string;
  rowVersion: number;
}

export interface WorkforceAgent {
  agentId: string;
  organizationId: string;
  definitionId: string;
  displayName: string;
  lifecycle: string;
  configurationRevision: string | number;
  operationalStatus: string;
  suspendedReason: string | null;
  effectiveFrom: string | null;
  retiredAt: string | null;
  supersededByAgentId: string | null;
  createdAt: string;
  updatedAt: string;
  rowVersion: number;
}

export interface AgentLifecycleEvent {
  eventId: string;
  organizationId: string;
  agentId: string;
  eventType: string;
  reason: string | null;
  actorPrincipalId: string;
  occurredAt: string;
}

export interface AgentCapability {
  capabilityId: string;
  organizationId: string;
  agentId: string;
  capabilityCode: string;
  createdAt: string;
}

export interface AgentServiceBinding {
  bindingId: string;
  organizationId: string;
  agentId: string;
  serviceIdentityId: string;
  bindingRole: string;
  boundAt: string;
  unboundAt: string | null;
  boundBy: string;
}

export interface JobDefinition {
  jobDefinitionId: string;
  organizationId: string;
  code: string;
  jobFamily: string | null;
  status: string;
  createdAt: string;
  updatedAt: string;
  rowVersion: number;
}

export interface JobVersion {
  jobVersionId: string;
  jobDefinitionId: string;
  organizationId: string;
  versionNo: number;
  title: string;
  level: string | null;
  summary: string | null;
  qualifications: string | null;
  effectiveFrom: string;
  effectiveTo: string | null;
  status: string;
  createdAt: string;
  updatedAt: string;
  rowVersion: number;
  duties: { dutyId: string; jobVersionId: string; description: string; sortOrder: number }[];
}

export interface Position {
  positionId: string;
  organizationId: string;
  unitId: string;
  jobDefinitionId: string;
  jobVersionId: string;
  code: string;
  titleOverride: string | null;
  levelOverride: string | null;
  headcount: number;
  engagementTypesAllowed: string | null;
  status: string;
  effectiveFrom: string;
  effectiveTo: string | null;
  closedAt: string | null;
  supersedesPositionId: string | null;
  sourceTemplateVersionId: string | null;
  sourceTemplateElementKey: string | null;
  createdAt: string;
  updatedAt: string;
  rowVersion: number;
}

export interface PositionAssignment {
  assignmentId: string;
  organizationId: string;
  positionId: string;
  holderKind: string;
  humanMemberId: string | null;
  agentId: string | null;
  assignmentType: string;
  startDate: string;
  endDate: string | null;
  status: string;
  source: string | null;
  assignedByPrincipalId: string;
  notes: string | null;
  createdAt: string;
  updatedAt: string;
  rowVersion: number;
}

export interface PositionVacancy {
  positionId: string;
  organizationId: string;
  unitId: string;
  asOfDate: string;
  headcount: number;
  coveringCount: number;
  vacant: boolean;
}

export interface PositionReportingRelationship {
  positionReportingId: string;
  organizationId: string;
  positionId: string;
  reportsToPositionId: string;
  relationshipType: string;
  effectiveFrom: string;
  effectiveTo: string | null;
  createdAt: string;
  rowVersion: number;
}

export interface ReportingLine {
  reportingLineId: string;
  organizationId: string;
  reportsKind: string;
  reportsHumanMemberId: string | null;
  reportsAgentId: string | null;
  managerKind: string;
  managerHumanMemberId: string | null;
  managerAgentId: string | null;
  managerPositionId: string | null;
  relationshipType: string;
  effectiveFrom: string;
  effectiveTo: string | null;
  notes: string | null;
  createdAt: string;
  updatedAt: string;
  rowVersion: number;
}

export interface OrganizationalRole {
  orgRoleId: string;
  organizationId: string;
  code: string;
  name: string;
  description: string | null;
  scopeKind: string;
  status: string;
  sourceTemplateVersionId: string | null;
  sourceTemplateElementKey: string | null;
  createdAt: string;
  updatedAt: string;
  rowVersion: number;
}

export interface RoleAuthority {
  orgRoleId: string;
  authorityId: string;
  organizationId: string;
  constraintJson: string | null;
  createdAt: string;
}

export interface RoleResponsibility {
  orgRoleId: string;
  responsibilityId: string;
  organizationId: string;
  createdAt: string;
}

export interface RoleAssignment {
  assignmentId: string;
  organizationId: string;
  orgRoleId: string;
  holderKind: string;
  humanMemberId: string | null;
  agentId: string | null;
  scopeKind: string;
  scopeUnitId: string | null;
  effectiveFrom: string;
  effectiveTo: string | null;
  status: string;
  assignedByPrincipalId: string;
  notes: string | null;
  createdAt: string;
  updatedAt: string;
  rowVersion: number;
}

export interface Responsibility {
  responsibilityId: string;
  organizationId: string;
  code: string;
  title: string;
  description: string | null;
  category: string;
  status: string;
  createdAt: string;
  updatedAt: string;
  rowVersion: number;
}

export interface ResponsibilityAssignment {
  assignmentId: string;
  organizationId: string;
  responsibilityId: string;
  targetKind: string;
  orgRoleId: string | null;
  scopeUnitId: string | null;
  positionId: string | null;
  humanMemberId: string | null;
  agentId: string | null;
  effectiveFrom: string;
  effectiveTo: string | null;
  status: string;
  source: string | null;
  createdAt: string;
  updatedAt: string;
  rowVersion: number;
}

export interface ApprovalAuthority {
  authorityId: string;
  organizationId: string;
  authorityCode: string;
  title: string;
  description: string | null;
  actionScope: string;
  requiresHuman: boolean;
  includeAncestorUnitScopes: boolean;
  status: string;
  createdAt: string;
  updatedAt: string;
  rowVersion: number;
}

interface FailureFree {
  organizationId: string;
}

export const workforceApi = {
  workforceMembers: (
    organizationId: string,
    includeEnded = false,
  ) =>
    request<FailureFree & { members: WorkforceMember[] }>(
      `${orgPath(organizationId)}/workforce/members${query({ includeEnded })}`,
    ),

  createWorkforceMember: (
    organizationId: string,
    body: {
      givenName: string;
      familyName?: string | null;
      displayName?: string | null;
      primaryEngagementType?: string | null;
      employmentStartDate?: string | null;
      employmentEndDate?: string | null;
    },
  ) =>
    request<WorkforceMember>(
      `${orgPath(organizationId)}/workforce/members`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  endWorkforceMember: (
    organizationId: string,
    memberId: string,
    body: { endDate?: string | null; reason?: string | null; expectedRowVersion: number },
  ) =>
    request<WorkforceMember>(
      `${orgPath(organizationId)}/workforce/members/${encodeURIComponent(memberId)}/end`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  linkWorkforceMemberUser: (
    organizationId: string,
    memberId: string,
    body: { userId: string; expectedRowVersion: number },
  ) =>
    request<WorkforceMember>(
      `${orgPath(organizationId)}/workforce/members/${encodeURIComponent(memberId)}/link-user`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  memberEngagements: (organizationId: string, memberId: string) =>
    request<FailureFree & { memberId?: string; engagements: MemberEngagement[] }>(
      `${orgPath(organizationId)}/workforce/members/${encodeURIComponent(memberId)}/engagements`,
    ),

  createMemberEngagement: (
    organizationId: string,
    memberId: string,
    body: {
      engagementType: string;
      startDate: string;
      endDate?: string | null;
      jobTitleText?: string | null;
    },
  ) =>
    request<MemberEngagement>(
      `${orgPath(organizationId)}/workforce/members/${encodeURIComponent(memberId)}/engagements`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  endMemberEngagement: (
    organizationId: string,
    memberId: string,
    engagementId: string,
    body: { endDate: string; reasonForEnding?: string | null; expectedRowVersion: number },
  ) =>
    request<MemberEngagement>(
      `${orgPath(organizationId)}/workforce/members/${encodeURIComponent(memberId)}/engagements/${encodeURIComponent(engagementId)}/end`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  memberContacts: (organizationId: string, memberId: string) =>
    request<FailureFree & { memberId?: string; contacts: MemberContact[] }>(
      `${orgPath(organizationId)}/workforce/members/${encodeURIComponent(memberId)}/contacts`,
    ),

  createMemberContact: (
    organizationId: string,
    memberId: string,
    body: { kind: string; value: string; isPrimary?: boolean },
  ) =>
    request<MemberContact>(
      `${orgPath(organizationId)}/workforce/members/${encodeURIComponent(memberId)}/contacts`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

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

  jobDefinitions: (organizationId: string) =>
    request<FailureFree & { jobDefinitions: JobDefinition[] }>(
      `${orgPath(organizationId)}/workforce/job-definitions`,
    ),

  createJobDefinition: (
    organizationId: string,
    body: { code: string; jobFamily?: string | null },
  ) =>
    request<JobDefinition>(
      `${orgPath(organizationId)}/workforce/job-definitions`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  jobDefinitionVersions: (organizationId: string, jobDefinitionId: string) =>
    request<FailureFree & { jobDefinitionId?: string; versions: JobVersion[] }>(
      `${orgPath(organizationId)}/workforce/job-definitions/${encodeURIComponent(jobDefinitionId)}/versions`,
    ),

  createJobVersion: (
    organizationId: string,
    jobDefinitionId: string,
    body: {
      versionNo: number;
      title: string;
      level?: string | null;
      summary?: string | null;
      qualifications?: string | null;
      effectiveFrom: string;
      effectiveTo?: string | null;
      duties?: string[];
    },
  ) =>
    request<JobVersion>(
      `${orgPath(organizationId)}/workforce/job-definitions/${encodeURIComponent(jobDefinitionId)}/versions`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  publishJobVersion: (
    organizationId: string,
    jobDefinitionId: string,
    jobVersionId: string,
    body: { expectedRowVersion: number },
  ) =>
    request<JobVersion>(
      `${orgPath(organizationId)}/workforce/job-definitions/${encodeURIComponent(jobDefinitionId)}/versions/${encodeURIComponent(jobVersionId)}/publish`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  positions: (
    organizationId: string,
    params: { asOf?: string; includeClosed?: boolean; unitId?: string } = {},
  ) =>
    request<FailureFree & { positions: Position[] }>(
      `${orgPath(organizationId)}/workforce/positions${query(params)}`,
    ),

  createPosition: (
    organizationId: string,
    body: {
      unitId: string;
      jobDefinitionId: string;
      jobVersionId: string;
      code: string;
      titleOverride?: string | null;
      levelOverride?: string | null;
      headcount: number;
      engagementTypesAllowed?: string | null;
      status?: string;
      effectiveFrom: string;
      effectiveTo?: string | null;
    },
  ) =>
    request<Position>(`${orgPath(organizationId)}/workforce/positions`, {
      method: 'POST',
      body: JSON.stringify(body),
    }),

  closePosition: (
    organizationId: string,
    positionId: string,
    body: { effectiveTo: string; expectedRowVersion: number; reason?: string | null },
  ) =>
    request<Position>(
      `${orgPath(organizationId)}/workforce/positions/${encodeURIComponent(positionId)}/close`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  positionAssignments: (
    organizationId: string,
    positionId: string,
    includeEnded = true,
  ) =>
    request<FailureFree & { positionId?: string; assignments: PositionAssignment[] }>(
      `${orgPath(organizationId)}/workforce/positions/${encodeURIComponent(positionId)}/assignments${query({ includeEnded })}`,
    ),

  createPositionAssignment: (
    organizationId: string,
    positionId: string,
    body: {
      holderKind: string;
      humanMemberId?: string | null;
      agentId?: string | null;
      assignmentType: string;
      startDate: string;
      endDate?: string | null;
      notes?: string | null;
      status?: string;
    },
  ) =>
    request<PositionAssignment>(
      `${orgPath(organizationId)}/workforce/positions/${encodeURIComponent(positionId)}/assignments`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  endPositionAssignment: (
    organizationId: string,
    positionId: string,
    assignmentId: string,
    body: { endDate: string; expectedRowVersion: number },
  ) =>
    request<PositionAssignment>(
      `${orgPath(organizationId)}/workforce/positions/${encodeURIComponent(positionId)}/assignments/${encodeURIComponent(assignmentId)}/end`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  transitionPositionAssignment: (
    organizationId: string,
    assignmentId: string,
    action: 'activate' | 'cancel',
    body: { expectedRowVersion: number; reason?: string | null },
  ) =>
    request<PositionAssignment>(
      `${orgPath(organizationId)}/workforce/assignments/${encodeURIComponent(assignmentId)}/${action}`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  positionVacancies: (organizationId: string, asOf?: string) =>
    request<FailureFree & { asOf?: string; vacancies: PositionVacancy[] }>(
      `${orgPath(organizationId)}/workforce/positions/vacancies${query({ asOf })}`,
    ),

  positionReportingRelationships: (
    organizationId: string,
    positionId: string,
  ) =>
    request<FailureFree & { positionId?: string; reportingRelationships: PositionReportingRelationship[] }>(
      `${orgPath(organizationId)}/workforce/positions/${encodeURIComponent(positionId)}/reporting-relationships`,
    ),

  createPositionReportingRelationship: (
    organizationId: string,
    positionId: string,
    body: {
      reportsToPositionId: string;
      relationshipType: string;
      effectiveFrom: string;
      effectiveTo?: string | null;
    },
  ) =>
    request<PositionReportingRelationship>(
      `${orgPath(organizationId)}/workforce/positions/${encodeURIComponent(positionId)}/reporting-relationships`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  reportingLines: (organizationId: string, includeEnded = true) =>
    request<FailureFree & { reportingLines: ReportingLine[] }>(
      `${orgPath(organizationId)}/workforce/reporting-lines${query({ includeEnded })}`,
    ),

  organizationalRoles: (organizationId: string, includeArchived = true) =>
    request<FailureFree & { organizationalRoles: OrganizationalRole[] }>(
      `${orgPath(organizationId)}/organizational-roles${query({ includeArchived })}`,
    ),

  createOrganizationalRole: (
    organizationId: string,
    body: { code: string; name: string; description?: string | null; scopeKind: string },
  ) =>
    request<OrganizationalRole>(
      `${orgPath(organizationId)}/organizational-roles`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  archiveOrganizationalRole: (
    organizationId: string,
    roleId: string,
    expectedRowVersion: number,
  ) =>
    request<OrganizationalRole>(
      `${orgPath(organizationId)}/organizational-roles/${encodeURIComponent(roleId)}/archive`,
      { method: 'POST', body: JSON.stringify({ expectedRowVersion }) },
    ),

  roleAuthorities: (organizationId: string, roleId: string) =>
    request<FailureFree & { roleId?: string; authorities: RoleAuthority[] }>(
      `${orgPath(organizationId)}/organizational-roles/${encodeURIComponent(roleId)}/authorities`,
    ),

  replaceRoleAuthorities: (
    organizationId: string,
    roleId: string,
    authorities: { authorityId: string; constraintJson?: string | null }[],
  ) =>
    request<FailureFree & { roleId?: string; authorities: RoleAuthority[] }>(
      `${orgPath(organizationId)}/organizational-roles/${encodeURIComponent(roleId)}/authorities`,
      { method: 'PUT', body: JSON.stringify({ authorities }) },
    ),

  roleResponsibilities: (organizationId: string, roleId: string) =>
    request<FailureFree & { roleId?: string; responsibilities: RoleResponsibility[] }>(
      `${orgPath(organizationId)}/organizational-roles/${encodeURIComponent(roleId)}/responsibilities`,
    ),

  replaceRoleResponsibilities: (
    organizationId: string,
    roleId: string,
    responsibilityIds: string[],
  ) =>
    request<FailureFree & { roleId?: string; responsibilities: RoleResponsibility[] }>(
      `${orgPath(organizationId)}/organizational-roles/${encodeURIComponent(roleId)}/responsibilities`,
      { method: 'PUT', body: JSON.stringify({ responsibilityIds }) },
    ),

  roleAssignments: (
    organizationId: string,
    params: { orgRoleId?: string; includeEnded?: boolean } = {},
  ) =>
    request<FailureFree & { assignments: RoleAssignment[] }>(
      `${orgPath(organizationId)}/organizational-roles/assignments${query(params)}`,
    ),

  createRoleAssignment: (
    organizationId: string,
    body: {
      orgRoleId: string;
      holderKind: string;
      humanMemberId?: string | null;
      agentId?: string | null;
      scopeKind: string;
      scopeUnitId?: string | null;
      effectiveFrom: string;
      effectiveTo?: string | null;
      notes?: string | null;
    },
  ) =>
    request<RoleAssignment>(
      `${orgPath(organizationId)}/organizational-roles/assignments`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  endRoleAssignment: (
    organizationId: string,
    assignmentId: string,
    body: { effectiveTo: string; expectedRowVersion: number; reason?: string | null },
  ) =>
    request<RoleAssignment>(
      `${orgPath(organizationId)}/organizational-roles/assignments/${encodeURIComponent(assignmentId)}/end`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  responsibilities: (organizationId: string, includeArchived = true) =>
    request<FailureFree & { responsibilities: Responsibility[] }>(
      `${orgPath(organizationId)}/responsibilities${query({ includeArchived })}`,
    ),

  createResponsibility: (
    organizationId: string,
    body: { code: string; title: string; description?: string | null; category: string },
  ) =>
    request<Responsibility>(`${orgPath(organizationId)}/responsibilities`, {
      method: 'POST',
      body: JSON.stringify(body),
    }),

  archiveResponsibility: (
    organizationId: string,
    responsibilityId: string,
    expectedRowVersion: number,
  ) =>
    request<Responsibility>(
      `${orgPath(organizationId)}/responsibilities/${encodeURIComponent(responsibilityId)}/archive`,
      { method: 'POST', body: JSON.stringify({ expectedRowVersion }) },
    ),

  responsibilityAssignments: (
    organizationId: string,
    includeEnded = true,
  ) =>
    request<FailureFree & { assignments: ResponsibilityAssignment[] }>(
      `${orgPath(organizationId)}/responsibility-assignments${query({ includeEnded })}`,
    ),

  createResponsibilityAssignment: (
    organizationId: string,
    body: {
      responsibilityId: string;
      targetKind: string;
      orgRoleId?: string | null;
      scopeUnitId?: string | null;
      positionId?: string | null;
      humanMemberId?: string | null;
      agentId?: string | null;
      effectiveFrom: string;
      effectiveTo?: string | null;
      source?: string | null;
    },
  ) =>
    request<ResponsibilityAssignment>(
      `${orgPath(organizationId)}/responsibility-assignments`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  endResponsibilityAssignment: (
    organizationId: string,
    assignmentId: string,
    body: { effectiveTo: string; expectedRowVersion: number },
  ) =>
    request<ResponsibilityAssignment>(
      `${orgPath(organizationId)}/responsibility-assignments/${encodeURIComponent(assignmentId)}/end`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  approvalAuthorities: (organizationId: string, includeArchived = true) =>
    request<FailureFree & { authorities: ApprovalAuthority[] }>(
      `${orgPath(organizationId)}/governance/authorities${query({ includeArchived })}`,
    ),

  createApprovalAuthority: (
    organizationId: string,
    body: {
      authorityCode: string;
      title: string;
      description?: string | null;
      actionScope: string;
      requiresHuman: boolean;
      includeAncestorUnitScopes: boolean;
    },
  ) =>
    request<ApprovalAuthority>(
      `${orgPath(organizationId)}/governance/authorities`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  archiveApprovalAuthority: (
    organizationId: string,
    authorityId: string,
    expectedRowVersion: number,
  ) =>
    request<ApprovalAuthority>(
      `${orgPath(organizationId)}/governance/authorities/${encodeURIComponent(authorityId)}/archive`,
      { method: 'POST', body: JSON.stringify({ expectedRowVersion }) },
    ),
};
