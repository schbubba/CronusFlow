import { request } from './http';
import { orgPath, query, type FailureFree } from './workforceApi.helpers';
import type {
  ApprovalAuthority,
  OrganizationalRole,
  Responsibility,
  ResponsibilityAssignment,
  RoleAssignment,
  RoleAuthority,
  RoleResponsibility,
} from './workforceApi.types';

export const workforceGovernanceApi = {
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
