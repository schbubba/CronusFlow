import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { reply } from '../test/reply';
import { SessionPermissionsProvider } from '../lib/sessionPermissions';
import { OrganizationsPage } from './OrganizationsPage';

const ownerPermissions = [
  'organization.create',
  'organization.read',
  'organization.update',
  'organization.remove',
  'organization.members.read',
  'organization.members.manage',
  'organization.ownership.transfer',
  'organization.service_identities.read',
  'organization.service_identities.manage',
  'project.create',
  'project.read',
];

const identity = {
  mode: 'Network',
  actor: 'owner',
  scopes: ['read', 'run', 'approve', 'admin'],
  kind: 'owner',
  userId: 'u_owner',
  displayName: 'Owner',
  permissions: ownerPermissions,
};

const timestamp = '2026-12-29T00:00:00Z';

type TestOrganization = {
  organizationId: string;
  name: string;
  description: string | null;
  ownerUserId: string;
  status: string;
  parentOrganizationId?: string | null;
  parent?: { organizationId: string; name: string; status: string } | null;
  isActive: boolean;
  roles: string[];
  permissions: string[];
  createdAt: string;
  updatedAt: string;
};

type TestChild = {
  organizationId: string;
  name: string;
  status: string;
};

function organization(
  organizationId: string,
  name: string,
  overrides: Partial<TestOrganization> = {},
): TestOrganization {
  return {
    organizationId,
    name,
    description: null,
    ownerUserId: 'u_owner',
    status: 'active',
    parentOrganizationId: null,
    parent: null,
    isActive: false,
    roles: ['owner'],
    permissions: ownerPermissions,
    createdAt: timestamp,
    updatedAt: timestamp,
    ...overrides,
  };
}

function renderPage(sessionIdentity = identity) {
  return render(
    <SessionPermissionsProvider identity={sessionIdentity}>
      <OrganizationsPage />
    </SessionPermissionsProvider>,
  );
}

function baseHandlers(
  organizations: TestOrganization[],
  childrenByOrganization: Record<string, TestChild[]>,
) {
  return (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    const method = init?.method ?? 'GET';
    if (url === '/api/organizations' && method === 'GET') {
      return Promise.resolve(reply(organizations));
    }
    if (url === '/api/invitations' && method === 'GET') {
      return Promise.resolve(reply([]));
    }
    if (/\/api\/organizations\/[^/]+\/members$/.test(url) && method === 'GET') {
      const organizationId = url.split('/')[3];
      return Promise.resolve(reply({ organizationId, members: [] }));
    }
    if (
      /\/api\/organizations\/[^/]+\/invitations$/.test(url) &&
      method === 'GET'
    ) {
      return Promise.resolve(reply([]));
    }
    if (
      /\/api\/organizations\/[^/]+\/service-identities$/.test(url) &&
      method === 'GET'
    ) {
      return Promise.resolve(reply([]));
    }
    if (/\/api\/organizations\/[^/]+\/children$/.test(url) && method === 'GET') {
      const organizationId = url.split('/')[3];
      return Promise.resolve(
        reply({
          organizationId,
          children: childrenByOrganization[organizationId] ?? [],
        }),
      );
    }
    return Promise.resolve(reply({ error: 'not found' }, 404));
  };
}

afterEach(() => {
  vi.unstubAllGlobals();
});

describe('OrganizationsPage hierarchy', () => {
  it('shows direct hierarchy, groups the organization list and changes a parent', async () => {
    const user = userEvent.setup();
    const root = organization('org_root', 'Root organization', {
      isActive: true,
    });
    const middle = organization('org_middle', 'Middle organization', {
      parentOrganizationId: 'org_root',
      parent: {
        organizationId: 'org_root',
        name: 'Root organization',
        status: 'active',
      },
    });
    const other = organization('org_other', 'Other organization');
    const organizations = [root, middle, other];
    const childrenByOrganization: Record<string, TestChild[]> = {
      org_root: [
        {
          organizationId: 'org_middle',
          name: 'Middle organization',
          status: 'active',
        },
        {
          organizationId: 'org_hidden',
          name: 'Hidden organization',
          status: 'disabled',
        },
      ],
    };
    let organizationListCalls = 0;
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      if (url === '/api/organizations' && method === 'GET') {
        organizationListCalls += 1;
      }
      if (url === '/api/organizations/org_root/parent' && method === 'PUT') {
        const body = JSON.parse(String(init?.body)) as {
          parentOrganizationId: string;
        };
        const parent = organizations.find(
          (item) => item.organizationId === body.parentOrganizationId,
        )!;
        root.parentOrganizationId = parent.organizationId;
        root.parent = {
          organizationId: parent.organizationId,
          name: parent.name,
          status: parent.status,
        };
        return Promise.resolve(reply(root));
      }
      return Promise.resolve(
        baseHandlers(organizations, childrenByOrganization)(input, init),
      );
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPage();

    const region = await screen.findByRole('region', { name: 'Hierarchy' });
    expect(
      within(region).getByText(
        'This organization is a root organization. It has no parent.',
      ),
    ).toBeInTheDocument();

    const childList = await within(region).findByRole('list', {
      name: 'Direct child organizations',
    });
    const childItems = within(childList).getAllByRole('listitem');
    expect(childItems).toHaveLength(2);
    expect(
      within(childItems[0]).getByRole('button', {
        name: 'Manage child organization Middle organization',
      }),
    ).toBeInTheDocument();
    expect(
      within(childItems[1]).queryByRole('button'),
    ).not.toBeInTheDocument();

    const nested = screen.getByRole('list', {
      name: 'Child organizations of Root organization',
    });
    expect(within(nested).getByText('Middle organization')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Set parent' }));
    await user.selectOptions(
      screen.getByRole('combobox', { name: 'Parent organization' }),
      'org_other',
    );
    const callsBeforeSave = organizationListCalls;
    await user.click(screen.getByRole('button', { name: 'Save parent' }));

    expect(
      await screen.findByText('Parent organization changed to Other organization.'),
    ).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/organizations/org_root/parent',
      expect.objectContaining({
        method: 'PUT',
        body: JSON.stringify({ parentOrganizationId: 'org_other' }),
      }),
    );
    await waitFor(() =>
      expect(organizationListCalls).toBeGreaterThan(callsBeforeSave),
    );
    expect(
      within(region).getAllByText('Other organization').length,
    ).toBeGreaterThan(0);
    expect(
      within(region).queryByText(
        'This organization is a root organization. It has no parent.',
      ),
    ).not.toBeInTheDocument();

    await user.click(
      within(childItems[0]).getByRole('button', {
        name: 'Manage child organization Middle organization',
      }),
    );
    expect(
      await screen.findByText('Middle organization — active'),
    ).toBeInTheDocument();
  });

  it('shows read-only hierarchy metadata without parent controls for viewer roles', async () => {
    const viewer = organization('org_viewer', 'Viewer organization', {
      isActive: true,
      roles: ['viewer'],
      permissions: ['organization.read'],
      parentOrganizationId: 'org_parent',
      parent: {
        organizationId: 'org_parent',
        name: 'Parent organization',
        status: 'active',
      },
    });
    const organizations = [viewer];
    const childrenByOrganization: Record<string, TestChild[]> = {
      org_viewer: [
        {
          organizationId: 'org_hidden_child',
          name: 'Hidden child',
          status: 'active',
        },
      ],
    };
    vi.stubGlobal(
      'fetch',
      vi.fn(baseHandlers(organizations, childrenByOrganization)),
    );

    renderPage({
      ...identity,
      userId: 'u_viewer',
      actor: 'viewer',
      kind: 'viewer',
      permissions: ['organization.read'],
      scopes: ['read'],
    });

    const region = await screen.findByRole('region', { name: 'Hierarchy' });
    expect(
      within(region).getByRole('heading', {
        name: 'Parent organization',
        level: 3,
      }),
    ).toBeInTheDocument();
    expect(within(region).getAllByText('Parent organization').length).toBeGreaterThan(0);
    expect(
      await within(region).findByText('Hidden child'),
    ).toBeInTheDocument();
    expect(
      within(region).queryByRole('button', { name: /parent/ }),
    ).not.toBeInTheDocument();
    expect(
      within(region).queryByRole('combobox', { name: 'Parent organization' }),
    ).not.toBeInTheDocument();
    expect(
      within(region).getByText(
        /Setting or moving a parent needs organization\.update on both this organization and the proposed parent organization/,
      ),
    ).toBeInTheDocument();
  });

  it.each([
    [
      403,
      'Forbidden.',
      'Changing a parent needs organization.update on both this organization and the proposed parent organization, and a human session.',
    ],
    [
      404,
      'Not found.',
      'This organization or the proposed parent organization was not found or is not visible to your session.',
    ],
    [
      409,
      'The parent change would create a cycle.',
      'The parent change would create a cycle.',
    ],
    [
      409,
      'The parent change would exceed the maximum organization hierarchy depth of 8.',
      'The parent change would exceed the maximum organization hierarchy depth of 8.',
    ],
    [
      409,
      'Only active organizations can set or move a parent.',
      'Only active organizations can set or move a parent.',
    ],
    [
      409,
      'The proposed parent organization is removed.',
      'The proposed parent organization is removed.',
    ],
    [
      503,
      'The audit store is not available; the security-sensitive operation was refused.',
      'The audit store is not available. The parent was not changed. Try again when the audit store is available.',
    ],
  ])(
    'shows a clear parent error for status %i and keeps the selected parent',
    async (status, serverMessage, expectedMessage) => {
      const user = userEvent.setup();
      const root = organization('org_root', 'Root organization', {
        isActive: true,
      });
      const other = organization('org_other', 'Other organization');
      const organizations = [root, other];
      const base = baseHandlers(organizations, {});
      const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/organizations/org_root/parent') {
          return Promise.resolve(reply({ error: serverMessage }, status));
        }
        return base(input, init);
      });
      vi.stubGlobal('fetch', fetchMock);

      renderPage();

      await user.click(await screen.findByRole('button', { name: 'Set parent' }));
      const select = screen.getByRole('combobox', {
        name: 'Parent organization',
      });
      await user.selectOptions(select, 'org_other');
      await user.click(screen.getByRole('button', { name: 'Save parent' }));

      expect(await screen.findByText(expectedMessage)).toBeInTheDocument();
      expect(
        screen.getByText('Parent organization not changed'),
      ).toBeInTheDocument();
      expect(select).toHaveValue('org_other');
      expect(
        screen.getByRole('button', { name: 'Save parent' }),
      ).toBeInTheDocument();
    },
  );

  it.each([
    [
      403,
      'Forbidden.',
      'Clearing a parent needs organization.update on this organization and a human session.',
    ],
    [
      404,
      'Not found.',
      'This organization was not found or is not visible to your session.',
    ],
    [
      503,
      'The audit store is not available; the security-sensitive operation was refused.',
      'The audit store is not available. The parent was not changed. Try again when the audit store is available.',
    ],
  ])(
    'shows a clear error when clearing a parent fails with status %i',
    async (status, serverMessage, expectedMessage) => {
      const user = userEvent.setup();
      const child = organization('org_child', 'Child organization', {
        isActive: true,
        parentOrganizationId: 'org_parent',
        parent: {
          organizationId: 'org_parent',
          name: 'Parent organization',
          status: 'active',
        },
      });
      const base = baseHandlers([child], {});
      const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (
          url === '/api/organizations/org_child/parent' &&
          (init?.method ?? 'GET') === 'DELETE'
        ) {
          return Promise.resolve(reply({ error: serverMessage }, status));
        }
        return base(input, init);
      });
      vi.stubGlobal('fetch', fetchMock);

      renderPage();

      await user.click(
        await screen.findByRole('button', { name: 'Clear parent' }),
      );

      expect(await screen.findByText(expectedMessage)).toBeInTheDocument();
      expect(
        screen.getByText('Parent organization not changed'),
      ).toBeInTheDocument();
      expect(screen.getAllByText('Parent organization').length).toBeGreaterThan(0);
    },
  );

  it('reports a successful parent change when the organization list reload fails', async () => {
    const user = userEvent.setup();
    const root = organization('org_root', 'Root organization', {
      isActive: true,
    });
    const other = organization('org_other', 'Other organization');
    const organizations = [root, other];
    let organizationListCalls = 0;
    const base = baseHandlers(organizations, {});
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      if (url === '/api/organizations' && method === 'GET') {
        organizationListCalls += 1;
        if (organizationListCalls > 1) {
          return Promise.resolve(reply({ error: 'Host storage failed.' }, 500));
        }
      }
      if (url === '/api/organizations/org_root/parent' && method === 'PUT') {
        root.parentOrganizationId = 'org_other';
        root.parent = {
          organizationId: 'org_other',
          name: 'Other organization',
          status: 'active',
        };
        return Promise.resolve(reply(root));
      }
      return base(input, init);
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPage();

    await user.click(await screen.findByRole('button', { name: 'Set parent' }));
    await user.selectOptions(
      screen.getByRole('combobox', { name: 'Parent organization' }),
      'org_other',
    );
    await user.click(screen.getByRole('button', { name: 'Save parent' }));

    expect(
      await screen.findByText('Parent organization changed, reload failed'),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        'The parent changed, but the organization list did not reload. Reload organizations to see the current state.',
      ),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('combobox', { name: 'Parent organization' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Save parent' }),
    ).not.toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: 'Set parent' }),
    ).toHaveFocus();
    expect(
      fetchMock.mock.calls.filter(
        ([input, init]) =>
          String(input) === '/api/organizations/org_root/parent' &&
          (init?.method ?? 'GET') === 'PUT',
      ),
    ).toHaveLength(1);
  });

  it('clears a parent for a disabled organization', async () => {
    const user = userEvent.setup();
    const child = organization('org_child', 'Child organization', {
      status: 'disabled',
      isActive: true,
      parentOrganizationId: 'org_parent',
      parent: {
        organizationId: 'org_parent',
        name: 'Parent organization',
        status: 'disabled',
      },
    });
    const organizations = [child];
    let cleared = false;
    const base = baseHandlers(organizations, {});
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/organizations/org_child/parent' && (init?.method ?? 'GET') === 'DELETE') {
        cleared = true;
        child.parentOrganizationId = null;
        child.parent = null;
        return Promise.resolve(reply(child));
      }
      return base(input, init);
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPage();

    const region = await screen.findByRole('region', { name: 'Hierarchy' });
    expect(
      within(region).queryByRole('button', { name: 'Change parent' }),
    ).not.toBeInTheDocument();
    await user.click(
      within(region).getByRole('button', { name: 'Clear parent' }),
    );

    expect(
      await screen.findByText(
        'Parent organization cleared. This organization is now a root organization.',
      ),
    ).toBeInTheDocument();
    expect(cleared).toBe(true);
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/organizations/org_child/parent',
      expect.objectContaining({ method: 'DELETE' }),
    );
    await waitFor(() =>
      expect(
        within(region).getByText(
          'This organization is a root organization. It has no parent.',
        ),
      ).toBeInTheDocument(),
    );
  });

  it('shows a children read error with retry', async () => {
    const user = userEvent.setup();
    const root = organization('org_root', 'Root organization', {
      isActive: true,
    });
    const organizations = [root];
    let childrenCalls = 0;
    const base = baseHandlers(organizations, {});
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (/\/api\/organizations\/[^/]+\/children$/.test(url)) {
        childrenCalls += 1;
        if (childrenCalls === 1) {
          return Promise.resolve(reply({ error: 'Forbidden.' }, 403));
        }
        return Promise.resolve(
          reply({ organizationId: 'org_root', children: [] }),
        );
      }
      return base(input, init);
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPage();

    expect(
      await screen.findByText('Child organizations could not load'),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        'Reading child organizations needs organization.read on this organization.',
      ),
    ).toBeInTheDocument();
    await user.click(
      screen.getByRole('button', { name: 'Retry child organizations' }),
    );
    expect(
      await screen.findByText('This organization has no child organizations.'),
    ).toBeInTheDocument();
    expect(childrenCalls).toBe(2);
  });

  it('explains a blocked removal while child organizations exist', async () => {
    const user = userEvent.setup();
    const root = organization('org_root', 'Root organization', {
      isActive: true,
    });
    const organizations = [root];
    const childrenByOrganization: Record<string, TestChild[]> = {
      org_root: [
        {
          organizationId: 'org_child',
          name: 'Child organization',
          status: 'active',
        },
      ],
    };
    const base = baseHandlers(organizations, childrenByOrganization);
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/organizations/org_root/remove' && (init?.method ?? 'GET') === 'POST') {
        return Promise.resolve(
          reply(
            { error: 'The organization has direct child organizations.' },
            409,
          ),
        );
      }
      return base(input, init);
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPage();

    const region = await screen.findByRole('region', { name: 'Hierarchy' });
    expect(
      await within(region).findByText(
        /Removal is blocked while this organization has direct child organizations/,
      ),
    ).toBeInTheDocument();
    await user.click(
      screen.getByRole('button', { name: 'Remove organization' }),
    );
    const dialog = await screen.findByRole('dialog');
    await user.click(
      within(dialog).getByRole('button', { name: 'Remove organization' }),
    );
    expect(
      await screen.findByText('The organization has direct child organizations.'),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        /An organization with direct child organizations cannot be removed/,
      ),
    ).toBeInTheDocument();
  });
});
