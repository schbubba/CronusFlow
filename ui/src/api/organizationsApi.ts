import { request } from './http';
import type {
  Organization,
  OrganizationChildrenResponse,
  OrganizationInvitation,
  OrganizationMember,
  OrganizationRelationship,
  OrganizationRelationshipCreateRequest,
  OrganizationRelationshipsResponse,
  OrganizationUnit,
  OrganizationUnitArchiveRequest,
  OrganizationUnitCreateRequest,
  OrganizationUnitHistoryResponse,
  OrganizationUnitMoveRequest,
  OrganizationUnitTreeResponse,
  OrganizationUnitsResponse,
  OrganizationUnitUpdateRequest,
} from './types';

const orgPath = (organizationId: string) =>
  `/api/organizations/${encodeURIComponent(organizationId)}`;

export const organizationsApi = {
  organizations: () => request<Organization[]>('/api/organizations'),

  activeOrganization: () =>
    request<Organization>('/api/organizations/active'),

  setActiveOrganization: (organizationId: string) =>
    request<Organization>('/api/organizations/active', {
      method: 'PUT',
      body: JSON.stringify({ organizationId }),
    }),

  createOrganization: (body: { name: string; description?: string | null }) =>
    request<Organization>('/api/organizations', {
      method: 'POST',
      body: JSON.stringify(body),
    }),

  updateOrganization: (
    organizationId: string,
    body: { name?: string; description?: string | null },
  ) =>
    request<Organization>(orgPath(organizationId), {
      method: 'PATCH',
      body: JSON.stringify(body),
    }),

  disableOrganization: (organizationId: string) =>
    request<Organization>(`${orgPath(organizationId)}/disable`, {
      method: 'POST',
    }),

  enableOrganization: (organizationId: string) =>
    request<Organization>(`${orgPath(organizationId)}/enable`, {
      method: 'POST',
    }),

  removeOrganization: (organizationId: string) =>
    request<Organization>(`${orgPath(organizationId)}/remove`, {
      method: 'POST',
    }),

  organizationChildren: (organizationId: string) =>
    request<OrganizationChildrenResponse>(`${orgPath(organizationId)}/children`),

  setOrganizationParent: (organizationId: string, parentOrganizationId: string) =>
    request<Organization>(`${orgPath(organizationId)}/parent`, {
      method: 'PUT',
      body: JSON.stringify({ parentOrganizationId }),
    }),

  clearOrganizationParent: (organizationId: string) =>
    request<Organization>(`${orgPath(organizationId)}/parent`, {
      method: 'DELETE',
    }),

  leaveOrganization: (organizationId: string) =>
    request<void>(`${orgPath(organizationId)}/leave`, {
      method: 'POST',
    }),

  organizationUnits: (organizationId: string, includeArchived = false) =>
    request<OrganizationUnitsResponse>(
      `${orgPath(organizationId)}/units?includeArchived=${includeArchived}`,
    ),

  organizationUnitTree: (
    organizationId: string,
    options: { includeArchived?: boolean; asOf?: string } = {},
  ) => {
    const params = new URLSearchParams();
    if (options.includeArchived) {
      params.set('includeArchived', 'true');
    }
    if (options.asOf) {
      params.set('asOf', options.asOf);
    }
    const query = params.toString();
    return request<OrganizationUnitTreeResponse>(
      `${orgPath(organizationId)}/units/tree${query ? `?${query}` : ''}`,
    );
  },

  organizationUnit: (organizationId: string, unitId: string, asOf?: string) =>
    request<OrganizationUnit>(
      `${orgPath(organizationId)}/units/${encodeURIComponent(unitId)}${asOf ? `?asOf=${encodeURIComponent(asOf)}` : ''}`,
    ),

  createOrganizationUnit: (
    organizationId: string,
    body: OrganizationUnitCreateRequest,
  ) =>
    request<OrganizationUnit>(`${orgPath(organizationId)}/units`, {
      method: 'POST',
      body: JSON.stringify(body),
    }),

  updateOrganizationUnit: (
    organizationId: string,
    unitId: string,
    body: OrganizationUnitUpdateRequest,
  ) =>
    request<OrganizationUnit>(
      `${orgPath(organizationId)}/units/${encodeURIComponent(unitId)}`,
      { method: 'PATCH', body: JSON.stringify(body) },
    ),

  moveOrganizationUnit: (
    organizationId: string,
    unitId: string,
    body: OrganizationUnitMoveRequest,
  ) =>
    request<OrganizationUnit>(
      `${orgPath(organizationId)}/units/${encodeURIComponent(unitId)}/move`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  archiveOrganizationUnit: (
    organizationId: string,
    unitId: string,
    body: OrganizationUnitArchiveRequest,
  ) =>
    request<OrganizationUnit>(
      `${orgPath(organizationId)}/units/${encodeURIComponent(unitId)}/archive`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  organizationUnitHistory: (organizationId: string, unitId: string) =>
    request<OrganizationUnitHistoryResponse>(
      `${orgPath(organizationId)}/units/${encodeURIComponent(unitId)}/history`,
    ),

  organizationRelationships: (organizationId: string) =>
    request<OrganizationRelationshipsResponse>(
      `${orgPath(organizationId)}/relationships`,
    ),

  createOrganizationRelationship: (
    organizationId: string,
    body: OrganizationRelationshipCreateRequest,
  ) =>
    request<OrganizationRelationship>(
      `${orgPath(organizationId)}/relationships`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  endOrganizationRelationship: (
    organizationId: string,
    relationshipId: string,
    options: { effectiveTo?: string; rowVersion: number },
  ) => {
    const params = new URLSearchParams();
    params.set('relationshipId', relationshipId);
    if (options.effectiveTo) {
      params.set('effectiveTo', options.effectiveTo);
    }
    params.set('rowVersion', String(options.rowVersion));
    return request<OrganizationRelationship>(
      `${orgPath(organizationId)}/relationships?${params.toString()}`,
      { method: 'DELETE' },
    );
  },

  organizationMembers: (organizationId: string) =>
    request<{ organizationId: string; members: OrganizationMember[] }>(
      `${orgPath(organizationId)}/members`,
    ),

  setOrganizationMemberRoles: (
    organizationId: string,
    userId: string,
    roles: string[],
  ) =>
    request<OrganizationMember>(
      `${orgPath(organizationId)}/members/${encodeURIComponent(userId)}`,
      { method: 'PUT', body: JSON.stringify({ roles }) },
    ),

  removeOrganizationMember: (organizationId: string, userId: string) =>
    request<void>(
      `${orgPath(organizationId)}/members/${encodeURIComponent(userId)}`,
      { method: 'DELETE' },
    ),

  createOrganizationUser: (
    organizationId: string,
    body: {
      displayName: string;
      loginName: string;
      password: string;
      roles: string[];
    },
  ) =>
    request<OrganizationMember>(`${orgPath(organizationId)}/users`, {
      method: 'POST',
      body: JSON.stringify(body),
    }),

  organizationInvitations: (organizationId: string) =>
    request<OrganizationInvitation[]>(
      `${orgPath(organizationId)}/invitations`,
    ),

  inviteToOrganization: (
    organizationId: string,
    body: { userId?: string; loginName?: string; roles: string[] },
  ) =>
    request<OrganizationInvitation>(`${orgPath(organizationId)}/invitations`, {
      method: 'POST',
      body: JSON.stringify(body),
    }),

  revokeOrganizationInvitation: (
    organizationId: string,
    invitationId: string,
  ) =>
    request<void>(
      `${orgPath(organizationId)}/invitations/${encodeURIComponent(invitationId)}`,
      { method: 'DELETE' },
    ),

  myInvitations: () =>
    request<OrganizationInvitation[]>('/api/invitations'),

  acceptInvitation: (invitationId: string) =>
    request<OrganizationInvitation>(
      `/api/invitations/${encodeURIComponent(invitationId)}/accept`,
      { method: 'POST' },
    ),

  rejectInvitation: (invitationId: string) =>
    request<OrganizationInvitation>(
      `/api/invitations/${encodeURIComponent(invitationId)}/reject`,
      { method: 'POST' },
    ),

  transferOrganizationOwnership: (
    organizationId: string,
    body: { newOwnerUserId: string; previousOwnerRole?: string | null },
  ) =>
    request<Organization>(`${orgPath(organizationId)}/ownership`, {
      method: 'POST',
      body: JSON.stringify(body),
    }),
};
