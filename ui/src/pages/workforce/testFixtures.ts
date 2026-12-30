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
