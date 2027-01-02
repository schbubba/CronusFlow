// Generated from the original workforce API type declarations.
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
