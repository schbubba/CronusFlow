import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { reply } from '../test/reply';
import { OrganizationGovernancePage } from './OrganizationGovernancePage';
import { testOrganization, timestamp } from '../components/workforce/testFixtures';

function renderGovernancePage() {
  return render(
    <MemoryRouter
      initialEntries={['/organizations/org_alpha/governance']}
    >
      <Routes>
        <Route
          path="/organizations/:organizationId/governance"
          element={<OrganizationGovernancePage />}
        />
      </Routes>
    </MemoryRouter>,
  );
}

afterEach(() => {
  vi.unstubAllGlobals();
});

describe('OrganizationGovernancePage', () => {
  it('shows roles without permission toggles, maps authorities, and displays conflict and validation errors', async () => {
    const user = userEvent.setup();
    const roles = [
      {
        orgRoleId: 'role_1',
        organizationId: 'org_alpha',
        code: 'BOARD',
        name: 'Board approver',
        description: 'Approves budget decisions',
        scopeKind: 'organization',
        status: 'active',
        sourceTemplateVersionId: null,
        sourceTemplateElementKey: null,
        createdAt: timestamp,
        updatedAt: timestamp,
        rowVersion: 1,
      },
    ];
    const responsibilities = [
      {
        responsibilityId: 'resp_1',
        organizationId: 'org_alpha',
        code: 'GOV-1',
        title: 'Set budget',
        description: 'Own the annual budget',
        category: 'financial',
        status: 'active',
        createdAt: timestamp,
        updatedAt: timestamp,
        rowVersion: 1,
      },
    ];
    const authorities = [
      {
        authorityId: 'auth_1',
        organizationId: 'org_alpha',
        authorityCode: 'AP-1',
        title: 'Approve budget',
        description: null,
        actionScope: 'budget.approve',
        requiresHuman: true,
        includeAncestorUnitScopes: false,
        status: 'active',
        createdAt: timestamp,
        updatedAt: timestamp,
        rowVersion: 1,
      },
    ];
    const roleAssignments = [
      {
        assignmentId: 'ra_1',
        organizationId: 'org_alpha',
        orgRoleId: 'role_1',
        holderKind: 'human',
        humanMemberId: 'mem_1',
        agentId: null,
        scopeKind: 'organization',
        scopeUnitId: null,
        effectiveFrom: '2026-01-01',
        effectiveTo: null,
        status: 'active',
        assignedByPrincipalId: 'u_owner',
        notes: null,
        createdAt: timestamp,
        updatedAt: timestamp,
        rowVersion: 1,
      },
    ];
    const responsibilityAssignments = [
      {
        assignmentId: 'rsa_1',
        organizationId: 'org_alpha',
        responsibilityId: 'resp_1',
        targetKind: 'org_role',
        orgRoleId: 'role_1',
        scopeUnitId: null,
        positionId: null,
        humanMemberId: null,
        agentId: null,
        effectiveFrom: '2026-01-01',
        effectiveTo: null,
        status: 'active',
        source: null,
        createdAt: timestamp,
        updatedAt: timestamp,
        rowVersion: 1,
      },
    ];
    let roleAuthorities: {
      orgRoleId: string;
      authorityId: string;
      organizationId: string;
      constraintJson: string | null;
      createdAt: string;
    }[] = [
      {
        orgRoleId: 'role_1',
        authorityId: 'auth_1',
        organizationId: 'org_alpha',
        constraintJson: null,
        createdAt: timestamp,
      },
    ];
    const roleResponsibilities = [
      {
        orgRoleId: 'role_1',
        responsibilityId: 'resp_1',
        organizationId: 'org_alpha',
        createdAt: timestamp,
      },
    ];
    const members = [
      {
        memberId: 'mem_1',
        organizationId: 'org_alpha',
        userId: 'user_alice',
        givenName: 'Alice',
        familyName: 'Example',
        displayName: null,
        status: 'active',
        primaryEngagementType: 'employee',
        employmentStartDate: '2026-01-01',
        employmentEndDate: null,
        createdAt: timestamp,
        updatedAt: timestamp,
        rowVersion: 1,
      },
    ];
    const tree = [
      {
        unitId: 'unit_ops',
        organizationId: 'org_alpha',
        parentUnitId: null,
        unitType: 'department',
        name: 'Operations',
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
      },
    ];

    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      const base = url.split('?')[0];
      if (base === '/api/organizations' && method === 'GET') {
        return Promise.resolve(
          reply([
            testOrganization([
              'organization.read',
              'organization.structure.read',
              'workforce.read',
              'governance.manage',
            ]),
          ]),
        );
      }
      if (base === '/api/organizations/org_alpha/units/tree') {
        return Promise.resolve(reply({ organizationId: 'org_alpha', tree }));
      }
      if (base === '/api/organizations/org_alpha/workforce/members') {
        return Promise.resolve(
          reply({ organizationId: 'org_alpha', members }),
        );
      }
      if (base === '/api/organizations/org_alpha/workforce/agents') {
        return Promise.resolve(
          reply({ organizationId: 'org_alpha', agents: [] }),
        );
      }
      if (base === '/api/organizations/org_alpha/organizational-roles') {
        if (method === 'GET') {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', organizationalRoles: roles }),
          );
        }
        if (method === 'POST') {
          const body = JSON.parse(String(init?.body)) as { code: string };
          if (body.code === 'BOARD') {
            return Promise.resolve(
              reply(
                {
                  error:
                    'An organizational role with this code already exists.',
                },
                409,
              ),
            );
          }
          return Promise.resolve(reply(roles[0], 201));
        }
      }
      if (
        base ===
        '/api/organizations/org_alpha/organizational-roles/role_1/authorities'
      ) {
        if (method === 'GET') {
          return Promise.resolve(
            reply({
              organizationId: 'org_alpha',
              roleId: 'role_1',
              authorities: roleAuthorities,
            }),
          );
        }
        if (method === 'PUT') {
          const body = JSON.parse(String(init?.body)) as {
            authorities: { authorityId: string; constraintJson?: string | null }[];
          };
          roleAuthorities = body.authorities.map((binding) => ({
            orgRoleId: 'role_1',
            authorityId: binding.authorityId,
            organizationId: 'org_alpha',
            constraintJson: binding.constraintJson ?? null,
            createdAt: timestamp,
          }));
          return Promise.resolve(
            reply({
              organizationId: 'org_alpha',
              roleId: 'role_1',
              authorities: roleAuthorities,
            }),
          );
        }
      }
      if (
        base ===
        '/api/organizations/org_alpha/organizational-roles/role_1/responsibilities'
      ) {
        return Promise.resolve(
          reply({
            organizationId: 'org_alpha',
            roleId: 'role_1',
            responsibilities: roleResponsibilities,
          }),
        );
      }
      if (
        base === '/api/organizations/org_alpha/organizational-roles/assignments'
      ) {
        return Promise.resolve(
          reply({ organizationId: 'org_alpha', assignments: roleAssignments }),
        );
      }
      if (base === '/api/organizations/org_alpha/responsibilities') {
        if (method === 'GET') {
          return Promise.resolve(
            reply({
              organizationId: 'org_alpha',
              responsibilities,
            }),
          );
        }
        if (method === 'POST') {
          const body = JSON.parse(String(init?.body)) as { code: string };
          if (body.code === 'BAD') {
            return Promise.resolve(
              reply({ error: 'Responsibility code is required.' }, 400),
            );
          }
          return Promise.resolve(reply(responsibilities[0], 201));
        }
      }
      if (base === '/api/organizations/org_alpha/responsibility-assignments') {
        return Promise.resolve(
          reply({
            organizationId: 'org_alpha',
            assignments: responsibilityAssignments,
          }),
        );
      }
      if (base === '/api/organizations/org_alpha/governance/authorities') {
        return Promise.resolve(
          reply({ organizationId: 'org_alpha', authorities }),
        );
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderGovernancePage();

    await waitFor(() =>
      expect(screen.getByRole('heading', { name: 'Governance' })).toBeVisible(),
    );
    expect(
      await screen.findByRole('heading', { name: 'Role: Board approver' }),
    ).toBeVisible();
    const mappedAuthorities = await screen.findByRole('list', {
      name: 'Role approval authorities',
    });
    expect(
      within(mappedAuthorities).getByText('AP-1 — Approve budget'),
    ).toBeVisible();
    const mappedResponsibilities = screen.getByRole('list', {
      name: 'Role responsibilities',
    });
    expect(
      within(mappedResponsibilities).getByText('GOV-1 — Set budget'),
    ).toBeVisible();
    expect(
      screen.getByText(/do not grant CronusFlow permissions/i),
    ).toBeVisible();
    expect(screen.queryAllByRole('checkbox')).toHaveLength(0);
    expect(screen.queryAllByRole('switch')).toHaveLength(0);
    expect(
      screen.queryByRole('button', { name: /permission/i }),
    ).not.toBeInTheDocument();
    expect(
      screen.getAllByText('Alice Example').length,
    ).toBeGreaterThan(0);
    expect(
      screen.getByText(/Org Role: BOARD — Board approver/),
    ).toBeVisible();

    await user.click(
      screen.getByRole('button', { name: 'Archive role Board approver' }),
    );
    const archiveDialog = await screen.findByRole('dialog', {
      name: 'Archive Board approver?',
    });
    expect(archiveDialog).toBeVisible();
    await user.click(
      within(archiveDialog).getByRole('button', { name: 'Cancel' }),
    );
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();

    await user.click(
      screen.getByRole('button', {
        name: 'Detach authority AP-1 — Approve budget',
      }),
    );
    expect(await screen.findByText('Authority detached from role.')).toBeVisible();
    expect(
      await screen.findByText(
        'No approval authorities are attached to this role.',
      ),
    ).toBeVisible();

    await user.type(screen.getByLabelText('Role code'), 'BOARD');
    await user.type(screen.getByLabelText('Role name'), 'Duplicate role');
    await user.click(screen.getByRole('button', { name: 'Create role' }));
    expect(
      await screen.findByText(
        'An organizational role with this code already exists.',
      ),
    ).toBeVisible();

    await user.type(screen.getByLabelText('Responsibility code'), 'BAD');
    await user.type(screen.getByLabelText('Responsibility title'), 'Broken');
    await user.click(
      screen.getByRole('button', { name: 'Create responsibility' }),
    );
    expect(
      await screen.findByText('Responsibility code is required.'),
    ).toBeVisible();
  });

  it('does not expose permission toggles or authority management without governance.manage', async () => {
    let authorityCalls = 0;
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      const base = url.split('?')[0];
      if (base === '/api/organizations' && method === 'GET') {
        return Promise.resolve(
          reply([
            testOrganization([
              'organization.read',
              'organization.structure.read',
            ]),
          ]),
        );
      }
      if (base === '/api/organizations/org_alpha/units/tree') {
        return Promise.resolve(
          reply({ organizationId: 'org_alpha', tree: [] }),
        );
      }
      if (base === '/api/organizations/org_alpha/organizational-roles') {
        return Promise.resolve(
          reply({
            organizationId: 'org_alpha',
            organizationalRoles: [
              {
                orgRoleId: 'role_1',
                organizationId: 'org_alpha',
                code: 'BOARD',
                name: 'Board approver',
                description: null,
                scopeKind: 'organization',
                status: 'active',
                sourceTemplateVersionId: null,
                sourceTemplateElementKey: null,
                createdAt: timestamp,
                updatedAt: timestamp,
                rowVersion: 1,
              },
            ],
          }),
        );
      }
      if (
        base ===
        '/api/organizations/org_alpha/organizational-roles/role_1/authorities'
      ) {
        return Promise.resolve(
          reply({
            organizationId: 'org_alpha',
            roleId: 'role_1',
            authorities: [],
          }),
        );
      }
      if (
        base ===
        '/api/organizations/org_alpha/organizational-roles/role_1/responsibilities'
      ) {
        return Promise.resolve(
          reply({
            organizationId: 'org_alpha',
            roleId: 'role_1',
            responsibilities: [],
          }),
        );
      }
      if (
        base === '/api/organizations/org_alpha/organizational-roles/assignments'
      ) {
        return Promise.resolve(
          reply({ organizationId: 'org_alpha', assignments: [] }),
        );
      }
      if (base === '/api/organizations/org_alpha/responsibilities') {
        return Promise.resolve(
          reply({ organizationId: 'org_alpha', responsibilities: [] }),
        );
      }
      if (base === '/api/organizations/org_alpha/responsibility-assignments') {
        return Promise.resolve(
          reply({ organizationId: 'org_alpha', assignments: [] }),
        );
      }
      if (base === '/api/organizations/org_alpha/governance/authorities') {
        authorityCalls += 1;
        return Promise.resolve(
          reply({ organizationId: 'org_alpha', authorities: [] }),
        );
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderGovernancePage();

    expect(
      await screen.findByText(
        /Approval authority definitions need governance\.manage/i,
      ),
    ).toBeVisible();
    expect(
      screen.queryByRole('button', { name: 'Create role' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByLabelText('Authority code'),
    ).not.toBeInTheDocument();
    expect(screen.queryAllByRole('checkbox')).toHaveLength(0);
    expect(screen.queryAllByRole('switch')).toHaveLength(0);
    expect(authorityCalls).toBe(0);
  });
});
