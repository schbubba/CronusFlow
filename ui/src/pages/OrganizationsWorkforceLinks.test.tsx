import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import { reply } from '../test/reply';
import { SessionPermissionsProvider } from '../lib/sessionPermissions';
import { OrganizationsPage } from './OrganizationsPage';
import { testOrganization } from '../components/workforce/testFixtures';

const identity = {
  mode: 'Network',
  actor: 'owner',
  scopes: ['read', 'run', 'approve', 'admin'],
  kind: 'owner',
  userId: 'u_owner',
  displayName: 'Owner',
  permissions: [
    'organization.read',
    'organization.members.read',
    'organization.service_identities.read',
    'organization.structure.read',
    'workforce.read',
    'governance.manage',
    'project.read',
  ],
};

afterEach(() => {
  vi.unstubAllGlobals();
});

describe('OrganizationsPage workforce links', () => {
  it('adds navigation to new views while keeping existing organization sections', async () => {
    const org = testOrganization(identity.permissions);
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      if (url === '/api/organizations' && method === 'GET') {
        return Promise.resolve(reply([org]));
      }
      if (url === '/api/invitations' && method === 'GET') {
        return Promise.resolve(reply([]));
      }
      if (url === '/api/organizations/org_alpha/children' && method === 'GET') {
        return Promise.resolve(
          reply({ organizationId: 'org_alpha', children: [] }),
        );
      }
      if (url === '/api/organizations/org_alpha/members' && method === 'GET') {
        return Promise.resolve(
          reply({ organizationId: 'org_alpha', members: [] }),
        );
      }
      if (url === '/api/organizations/org_alpha/service-identities' && method === 'GET') {
        return Promise.resolve(reply([]));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <SessionPermissionsProvider identity={identity}>
        <OrganizationsPage />
      </SessionPermissionsProvider>,
    );

    await waitFor(() =>
      expect(
        screen.getByRole('heading', { name: 'Organizations' }),
      ).toBeVisible(),
    );
    expect(
      await screen.findByRole('heading', { name: 'Structure' }),
    ).toBeVisible();
    expect(
      screen.getByRole('link', { name: 'Open structure' }),
    ).toHaveAttribute('href', '/organizations/org_alpha/structure');
    expect(
      screen.getByRole('heading', { name: 'Workforce and governance' }),
    ).toBeVisible();
    expect(
      screen.getByRole('link', { name: 'Open workforce' }),
    ).toHaveAttribute('href', '/organizations/org_alpha/workforce');
    expect(
      screen.getByRole('link', { name: 'Open AI workforce' }),
    ).toHaveAttribute('href', '/organizations/org_alpha/workforce/agents');
    expect(
      screen.getByRole('link', { name: 'Open positions' }),
    ).toHaveAttribute('href', '/organizations/org_alpha/workforce/positions');
    expect(
      screen.getByRole('link', { name: 'Open governance' }),
    ).toHaveAttribute('href', '/organizations/org_alpha/governance');
    expect(
      screen.getByRole('heading', { name: 'Organization profile' }),
    ).toBeVisible();
    expect(
      screen.getByRole('heading', { name: 'Members and roles' }),
    ).toBeVisible();
  });
});
