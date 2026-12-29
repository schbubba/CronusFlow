import { afterEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { reply } from '../test/reply';
import { SessionPermissionsProvider } from '../lib/sessionPermissions';
import { OrganizationsPage } from './OrganizationsPage';
import { OrganizationStructurePage } from './OrganizationStructurePage';

const timestamp = '2026-12-29T10:00:00Z';

type TestOrganization = {
  organizationId: string;
  name: string;
  description: string | null;
  ownerUserId: string;
  status: string;
  isActive: boolean;
  roles: string[];
  permissions: string[];
  createdAt: string;
  updatedAt: string;
};

type TestUnit = {
  unitId: string;
  organizationId: string;
  parentUnitId: string | null;
  unitType: string;
  name: string;
  code: string | null;
  description: string | null;
  status: 'active' | 'archived';
  effectiveFrom: string;
  effectiveTo: string | null;
  sourceTemplateVersionId: string | null;
  sourceTemplateElementKey: string | null;
  createdAt: string;
  updatedAt: string;
  rowVersion: number;
};

type TestTreeNode = TestUnit & { children: TestTreeNode[] };

type TestHistory = {
  historyId: string;
  organizationId: string;
  unitId: string;
  validFrom: string;
  validTo: string | null;
  parentUnitId: string | null;
  unitType: string;
  name: string;
  code: string | null;
  status: string;
  changeReason: string | null;
  changedByPrincipalId: string;
  recordedAt: string;
};

type TestRelationship = {
  relationshipId: string;
  sourceOrganizationId: string;
  targetOrganizationId: string;
  relationshipType: string;
  effectiveFrom: string;
  effectiveTo: string | null;
  status: 'active' | 'ended';
  notes: string | null;
  createdAt: string;
  updatedAt: string;
  rowVersion: number;
};

const ownerPermissions = [
  'organization.create',
  'organization.read',
  'organization.update',
  'organization.remove',
  'organization.members.read',
  'organization.members.manage',
  'organization.service_identities.read',
  'organization.service_identities.manage',
  'organization.structure.read',
  'organization.structure.manage',
  'project.read',
];

const readOnlyPermissions = [
  'organization.read',
  'organization.members.read',
  'organization.structure.read',
];

function organization(
  organizationId: string,
  name: string,
  permissions = ownerPermissions,
): TestOrganization {
  return {
    organizationId,
    name,
    description: null,
    ownerUserId: 'u_owner',
    status: 'active',
    isActive: organizationId === 'org_alpha',
    roles: ['owner'],
    permissions,
    createdAt: timestamp,
    updatedAt: timestamp,
  };
}

function unit(
  unitId: string,
  name: string,
  overrides: Partial<TestUnit> = {},
): TestUnit {
  return {
    unitId,
    organizationId: 'org_alpha',
    parentUnitId: null,
    unitType: 'department',
    name,
    code: null,
    description: null,
    status: 'active',
    effectiveFrom: '2026-01-01',
    effectiveTo: null,
    sourceTemplateVersionId: null,
    sourceTemplateElementKey: null,
    createdAt: timestamp,
    updatedAt: timestamp,
    rowVersion: 1,
    ...overrides,
  };
}

function defaultTree(): TestTreeNode[] {
  const operations = unit('unit_ops', 'Operations', {
    unitType: 'division',
    code: 'OPS',
    description: 'Core operations',
  });
  const support = unit('unit_support', 'Support', {
    parentUnitId: 'unit_ops',
    unitType: 'team',
  });
  const finance = unit('unit_finance', 'Finance', {
    unitType: 'department',
    code: 'FIN',
  });
  return [
    { ...operations, children: [{ ...support, children: [] }] },
    { ...finance, children: [] },
  ];
}

const historyEntry: TestHistory = {
  historyId: 'hist_1',
  organizationId: 'org_alpha',
  unitId: 'unit_ops',
  validFrom: '2026-01-01',
  validTo: '2026-06-01',
  parentUnitId: null,
  unitType: 'division',
  name: 'Operations (old)',
  code: 'OPS',
  status: 'active',
  changeReason: 'Renamed',
  changedByPrincipalId: 'u_owner',
  recordedAt: timestamp,
};

function renderStructurePage() {
  return render(
    <SessionPermissionsProvider
      identity={{
        mode: 'Network',
        actor: 'owner',
        scopes: ['read', 'run', 'approve', 'admin'],
        permissions: ownerPermissions,
      }}
    >
      <MemoryRouter initialEntries={['/organizations/org_alpha/structure']}>
        <Routes>
          <Route
            path="/organizations/:organizationId/structure"
            element={<OrganizationStructurePage />}
          />
        </Routes>
      </MemoryRouter>
    </SessionPermissionsProvider>,
  );
}

function setupStructureFetch({
  permissions = ownerPermissions,
  tree = defaultTree(),
  history = [historyEntry],
  relationships = [] as TestRelationship[],
  mutateErrors = {} as Record<string, { status: number; error: string }>,
} = {}) {
  let currentTree = tree;
  let currentRelationships = relationships;
  const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    const method = init?.method ?? 'GET';
    const base = url.split('?')[0];
    if (url === '/api/organizations' && method === 'GET') {
      return Promise.resolve(
        reply([
          organization('org_alpha', 'Alpha organization', permissions),
          organization('org_beta', 'Beta organization', readOnlyPermissions),
        ]),
      );
    }
    if (base === '/api/organizations/org_alpha/units/tree' && method === 'GET') {
      return Promise.resolve(reply({ organizationId: 'org_alpha', tree: currentTree }));
    }
    if (base === '/api/organizations/org_alpha/relationships') {
      if (method === 'GET') {
        return Promise.resolve(
          reply({
            organizationId: 'org_alpha',
            relationships: currentRelationships,
          }),
        );
      }
      if (method === 'POST') {
        const error = mutateErrors.relationshipCreate;
        if (error) {
          return Promise.resolve(reply({ error: error.error }, error.status));
        }
        const body = JSON.parse(String(init?.body)) as {
          targetOrganizationId: string;
          relationshipType: string;
          effectiveFrom: string;
          effectiveTo?: string | null;
          notes?: string | null;
        };
        const created: TestRelationship = {
          relationshipId: 'rel_created',
          sourceOrganizationId: 'org_alpha',
          targetOrganizationId: body.targetOrganizationId,
          relationshipType: body.relationshipType,
          effectiveFrom: body.effectiveFrom,
          effectiveTo: body.effectiveTo ?? null,
          status: 'active',
          notes: body.notes ?? null,
          createdAt: timestamp,
          updatedAt: timestamp,
          rowVersion: 1,
        };
        currentRelationships = [...currentRelationships, created];
        return Promise.resolve(reply(created, 201));
      }
      if (method === 'DELETE') {
        const params = new URL(url, 'http://localhost').searchParams;
        const relationshipId = params.get('relationshipId') ?? '';
        const existing = currentRelationships.find(
          (item) => item.relationshipId === relationshipId,
        );
        if (!existing) {
          return Promise.resolve(reply({ error: 'Relationship not found.' }, 404));
        }
        const ended: TestRelationship = {
          ...existing,
          status: 'ended',
          effectiveTo: params.get('effectiveTo'),
          rowVersion: existing.rowVersion + 1,
          updatedAt: timestamp,
        };
        currentRelationships = currentRelationships.map((item) =>
          item.relationshipId === relationshipId ? ended : item,
        );
        return Promise.resolve(reply(ended));
      }
    }
    if (base === '/api/organizations/org_alpha/units' && method === 'POST') {
      const error = mutateErrors.unitCreate;
      if (error) {
        return Promise.resolve(reply({ error: error.error }, error.status));
      }
      const body = JSON.parse(String(init?.body)) as {
        parentUnitId?: string | null;
        unitType: string;
        name: string;
        code?: string | null;
        description?: string | null;
        effectiveFrom: string;
        changeReason?: string | null;
      };
      const created = unit('unit_created', body.name, {
        parentUnitId: body.parentUnitId ?? null,
        unitType: body.unitType,
        code: body.code ?? null,
        description: body.description ?? null,
        effectiveFrom: body.effectiveFrom,
      });
      const insert = (nodes: TestTreeNode[]): TestTreeNode[] => {
        if (!created.parentUnitId) {
          return [...nodes, { ...created, children: [] }];
        }
        return nodes.map((node) => {
          if (node.unitId === created.parentUnitId) {
            return {
              ...node,
              children: [...node.children, { ...created, children: [] }],
            };
          }
          return { ...node, children: insert(node.children) };
        });
      };
      currentTree = insert(currentTree);
      return Promise.resolve(reply(created, 201));
    }
    if (
      base.startsWith('/api/organizations/org_alpha/units/') &&
      base.endsWith('/history') &&
      method === 'GET'
    ) {
      const unitId = base.split('/')[5];
      return Promise.resolve(
        reply({
          organizationId: 'org_alpha',
          unitId,
          history: history.filter((item) => item.unitId === unitId),
        }),
      );
    }
    if (
      base.endsWith('/move') &&
      base.startsWith('/api/organizations/org_alpha/units/') &&
      method === 'POST'
    ) {
      const error = mutateErrors.unitMove;
      if (error) {
        return Promise.resolve(reply({ error: error.error }, error.status));
      }
      const unitId = base.split('/')[5];
      const existing = findUnit(currentTree, unitId);
      const body = JSON.parse(String(init?.body)) as {
        parentUnitId: string | null;
        effectiveFrom: string;
      };
      const updated = {
        ...existing!,
        parentUnitId: body.parentUnitId,
        rowVersion: existing!.rowVersion + 1,
      };
      currentTree = replaceUnit(currentTree, updated);
      return Promise.resolve(reply(updated));
    }
    if (
      base.endsWith('/archive') &&
      base.startsWith('/api/organizations/org_alpha/units/') &&
      method === 'POST'
    ) {
      const error = mutateErrors.unitArchive;
      if (error) {
        return Promise.resolve(reply({ error: error.error }, error.status));
      }
      const unitId = base.split('/')[5];
      const existing = findUnit(currentTree, unitId)!;
      const body = JSON.parse(String(init?.body)) as { effectiveFrom: string };
      const updated: TestUnit = {
        ...existing,
        status: 'archived',
        effectiveTo: body.effectiveFrom,
        rowVersion: existing.rowVersion + 1,
      };
      currentTree = replaceUnit(currentTree, updated);
      return Promise.resolve(reply(updated));
    }
    if (
      base.startsWith('/api/organizations/org_alpha/units/') &&
      method === 'PATCH'
    ) {
      const unitId = base.split('/')[5];
      const existing = findUnit(currentTree, unitId)!;
      const body = JSON.parse(String(init?.body)) as {
        unitType: string;
        name: string;
        code?: string | null;
        description?: string | null;
        effectiveFrom: string;
      };
      const updated = {
        ...existing,
        unitType: body.unitType,
        name: body.name,
        code: body.code ?? null,
        description: body.description ?? null,
        effectiveFrom: body.effectiveFrom,
        rowVersion: existing.rowVersion + 1,
      };
      currentTree = replaceUnit(currentTree, updated);
      return Promise.resolve(reply(updated));
    }
    return Promise.resolve(reply({ error: 'not found' }, 404));
  });
  vi.stubGlobal('fetch', fetchMock);
  return { fetchMock };
}

function findUnit(
  nodes: TestTreeNode[],
  unitId: string,
): TestTreeNode | null {
  for (const node of nodes) {
    if (node.unitId === unitId) {
      return node;
    }
    const nested = findUnit(node.children, unitId);
    if (nested) {
      return nested;
    }
  }
  return null;
}

function replaceUnit(
  nodes: TestTreeNode[],
  updated: TestUnit,
): TestTreeNode[] {
  return nodes.map((node) => {
    if (node.unitId === updated.unitId) {
      return { ...updated, children: node.children };
    }
    return { ...node, children: replaceUnit(node.children, updated) };
  });
}

afterEach(() => {
  vi.unstubAllGlobals();
  window.localStorage.clear();
});

describe('OrganizationStructurePage', () => {
  it('renders an accessible unit tree and unit history', async () => {
    const user = userEvent.setup();
    setupStructureFetch();
    renderStructurePage();

    const tree = await screen.findByRole('list', {
      name: 'Organization units',
    });
    const operations = within(tree)
      .getByText('Operations')
      .closest('li')!;
    expect(within(operations).getByText('Operations')).toBeInTheDocument();
    expect(
      within(operations).getAllByText(/Effective 2026-01-01/).length,
    ).toBeGreaterThan(0);
    const support = within(tree)
      .getByText('Support')
      .closest('li')!;
    expect(support).toHaveAttribute('data-level', '2');
    expect(
      within(operations).getByRole('list'),
    ).toContainElement(support);

    await user.click(
      screen.getByRole('button', { name: 'View history for Operations' }),
    );
    expect(
      await screen.findByRole('heading', { name: 'Unit history: Operations' }),
    ).toBeInTheDocument();
    expect(await screen.findByText('Operations (old)')).toBeInTheDocument();
    expect(screen.getByText(/Valid 2026-01-01 to 2026-06-01/)).toBeInTheDocument();
    expect(screen.getByText(/Reason: Renamed/)).toBeInTheDocument();
  });

  it('supports tree arrow keys and dialog focus containment', async () => {
    const user = userEvent.setup();
    setupStructureFetch();
    renderStructurePage();

    const tree = await screen.findByRole('list', {
      name: 'Organization units',
    });
    const operations = within(tree)
      .getByText('Operations')
      .closest('li')!;
    const support = within(tree)
      .getByText('Support')
      .closest('li')!;
    within(operations)
      .getByRole('button', { name: 'View history for Operations' })
      .focus();
    await user.keyboard('{ArrowDown}');
    expect(document.activeElement).toBe(support);
    await user.keyboard('{ArrowUp}');
    expect(document.activeElement).toBe(operations);
    await user.keyboard('{ArrowRight}');
    expect(document.activeElement).toBe(support);
    await user.keyboard('{ArrowLeft}');
    expect(document.activeElement).toBe(operations);
    await user.keyboard('{End}');
    expect(document.activeElement).toBe(
      within(tree).getByText('Finance').closest('li'),
    );

    const trigger = screen.getByRole('button', { name: 'Create unit' });
    await user.click(trigger);
    const dialog = await screen.findByRole('dialog', { name: 'Create unit' });
    expect(dialog).toContainElement(document.activeElement as HTMLElement);
    await user.keyboard('{Escape}');
    await waitFor(() =>
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument(),
    );
    expect(trigger).toHaveFocus();
  });

  it('creates, edits, moves and archives units with effective dates', async () => {
    const user = userEvent.setup();
    const { fetchMock } = setupStructureFetch();
    renderStructurePage();

    await screen.findByRole('list', { name: 'Organization units' });

    await user.click(screen.getByRole('button', { name: 'Create unit' }));
    const createDialog = await screen.findByRole('dialog', { name: 'Create unit' });
    await user.type(within(createDialog).getByLabelText('Unit name'), 'Legal');
    await user.selectOptions(
      within(createDialog).getByLabelText('Unit type'),
      'office',
    );
    await user.selectOptions(
      within(createDialog).getByLabelText('Parent unit'),
      'unit_finance',
    );
    await user.type(within(createDialog).getByLabelText('Code'), 'LEG');
    fireEvent.change(within(createDialog).getByLabelText('Effective date'), {
      target: { value: '2026-07-01' },
    });
    await user.type(
      within(createDialog).getByLabelText('Change reason'),
      'New legal office',
    );
    await user.click(within(createDialog).getByRole('button', { name: 'Create unit' }));
    expect(
      await screen.findByText('Unit "Legal" created.'),
    ).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/organizations/org_alpha/units',
      expect.objectContaining({
        method: 'POST',
        body: JSON.stringify({
          parentUnitId: 'unit_finance',
          unitType: 'office',
          name: 'Legal',
          code: 'LEG',
          description: null,
          effectiveFrom: '2026-07-01',
          changeReason: 'New legal office',
        }),
      }),
    );

    await user.click(screen.getByRole('button', { name: 'Edit Operations' }));
    const editDialog = await screen.findByRole('dialog', {
      name: 'Edit unit Operations',
    });
    const nameInput = within(editDialog).getByLabelText('Unit name');
    await user.clear(nameInput);
    await user.type(nameInput, 'Operations and Delivery');
    fireEvent.change(within(editDialog).getByLabelText('Effective date'), {
      target: { value: '2026-08-01' },
    });
    await user.click(within(editDialog).getByRole('button', { name: 'Save changes' }));
    expect(
      await screen.findByText('Unit "Operations and Delivery" updated.'),
    ).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/organizations/org_alpha/units/unit_ops',
      expect.objectContaining({
        method: 'PATCH',
        body: JSON.stringify({
          unitType: 'division',
          name: 'Operations and Delivery',
          code: 'OPS',
          description: 'Core operations',
          effectiveFrom: '2026-08-01',
          expectedRowVersion: 1,
          changeReason: null,
        }),
      }),
    );

    await user.click(screen.getByRole('button', { name: 'Move Support' }));
    const moveDialog = await screen.findByRole('dialog', {
      name: 'Move unit Support',
    });
    expect(
      within(moveDialog).queryByRole('option', { name: 'Support' }),
    ).not.toBeInTheDocument();
    await user.selectOptions(
      within(moveDialog).getByLabelText('New parent unit'),
      'unit_finance',
    );
    fireEvent.change(within(moveDialog).getByLabelText('Effective date'), {
      target: { value: '2026-09-01' },
    });
    await user.type(within(moveDialog).getByLabelText('Change reason'), 'Reorg');
    await user.click(within(moveDialog).getByRole('button', { name: 'Confirm move' }));
    expect(await screen.findByText('Unit "Support" moved.')).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/organizations/org_alpha/units/unit_support/move',
      expect.objectContaining({
        method: 'POST',
        body: JSON.stringify({
          parentUnitId: 'unit_finance',
          effectiveFrom: '2026-09-01',
          expectedRowVersion: 1,
          changeReason: 'Reorg',
        }),
      }),
    );

    await user.click(screen.getByRole('button', { name: 'Archive Finance' }));
    const archiveDialog = await screen.findByRole('dialog', {
      name: 'Archive unit Finance',
    });
    expect(
      within(archiveDialog).getByText(/open positions block archival/),
    ).toBeInTheDocument();
    fireEvent.change(within(archiveDialog).getByLabelText('Effective date'), {
      target: { value: '2026-10-01' },
    });
    await user.type(within(archiveDialog).getByLabelText('Change reason'), 'Closed');
    await user.click(
      within(archiveDialog).getByRole('button', { name: 'Archive unit' }),
    );
    expect(
      await screen.findByText('Unit "Finance" archived.'),
    ).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/organizations/org_alpha/units/unit_finance/archive',
      expect.objectContaining({
        method: 'POST',
        body: JSON.stringify({
          effectiveFrom: '2026-10-01',
          expectedRowVersion: 1,
          changeReason: 'Closed',
        }),
      }),
    );
  });

  it('shows conflict messages in unit dialogs and keeps them open', async () => {
    const user = userEvent.setup();
    setupStructureFetch({
      mutateErrors: {
        unitCreate: {
          status: 409,
          error: 'An active sibling unit named "Finance" already exists.',
        },
        unitMove: {
          status: 409,
          error: 'A unit cannot be moved under itself or one of its descendants.',
        },
        unitArchive: {
          status: 409,
          error: 'Unit has 2 open positions. Move or close them before archiving.',
        },
      },
    });
    renderStructurePage();

    await screen.findByRole('list', { name: 'Organization units' });
    await user.click(screen.getByRole('button', { name: 'Create unit' }));
    const createDialog = await screen.findByRole('dialog', { name: 'Create unit' });
    await user.type(within(createDialog).getByLabelText('Unit name'), 'Finance');
    await user.click(within(createDialog).getByRole('button', { name: 'Create unit' }));
    expect(
      await within(createDialog).findByRole('alert'),
    ).toHaveTextContent('An active sibling unit named "Finance" already exists.');
    expect(screen.getByRole('dialog', { name: 'Create unit' })).toBeInTheDocument();
    await user.click(within(createDialog).getByRole('button', { name: 'Cancel' }));

    await user.click(screen.getByRole('button', { name: 'Move Operations' }));
    const moveDialog = await screen.findByRole('dialog', {
      name: 'Move unit Operations',
    });
    await user.click(within(moveDialog).getByRole('button', { name: 'Confirm move' }));
    expect(await within(moveDialog).findByRole('alert')).toHaveTextContent(
      'A unit cannot be moved under itself or one of its descendants.',
    );
    await user.click(within(moveDialog).getByRole('button', { name: 'Cancel' }));

    await user.click(screen.getByRole('button', { name: 'Archive Operations' }));
    const archiveDialog = await screen.findByRole('dialog', {
      name: 'Archive unit Operations',
    });
    fireEvent.change(within(archiveDialog).getByLabelText('Effective date'), {
      target: { value: '2026-11-01' },
    });
    await user.click(
      within(archiveDialog).getByRole('button', { name: 'Archive unit' }),
    );
    expect(await within(archiveDialog).findByRole('alert')).toHaveTextContent(
      'Unit has 2 open positions. Move or close them before archiving.',
    );
  });

  it('lists, creates and ends separate-organization relationships', async () => {
    const user = userEvent.setup();
    const relationship: TestRelationship = {
      relationshipId: 'rel_1',
      sourceOrganizationId: 'org_alpha',
      targetOrganizationId: 'org_beta',
      relationshipType: 'partner',
      effectiveFrom: '2026-02-01',
      effectiveTo: null,
      status: 'active',
      notes: 'Joint venture',
      createdAt: timestamp,
      updatedAt: timestamp,
      rowVersion: 1,
    };
    const { fetchMock } = setupStructureFetch({
      relationships: [relationship],
    });
    renderStructurePage();

    const list = await screen.findByRole('list', {
      name: 'Organization relationships',
    });
    expect(within(list).getByText('Beta organization')).toBeInTheDocument();
    expect(within(list).getByText(/Partner · active/)).toBeInTheDocument();
    expect(within(list).getByText('Joint venture')).toBeInTheDocument();
    expect(
      screen.getByText(
        /They do not grant access, roles, membership or permissions/,
      ),
    ).toBeInTheDocument();

    await user.selectOptions(
      screen.getByLabelText('Target organization'),
      'org_beta',
    );
    await user.selectOptions(
      screen.getByLabelText('Relationship type'),
      'supplier',
    );
    fireEvent.change(screen.getByLabelText('Start date'), {
      target: { value: '2026-03-01' },
    });
    await user.type(screen.getByLabelText('Notes'), 'Supplies materials');
    await user.click(screen.getByRole('button', { name: 'Add relationship' }));
    expect(await screen.findByText('Relationship added.')).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/organizations/org_alpha/relationships',
      expect.objectContaining({
        method: 'POST',
        body: JSON.stringify({
          targetOrganizationId: 'org_beta',
          relationshipType: 'supplier',
          effectiveFrom: '2026-03-01',
          effectiveTo: null,
          notes: 'Supplies materials',
        }),
      }),
    );

    const relationshipList = screen.getByRole('list', {
      name: 'Organization relationships',
    });
    expect(within(relationshipList).getAllByRole('listitem')).toHaveLength(2);
    await user.click(
      within(relationshipList).getAllByRole('button', {
        name: 'End relationship with Beta organization',
      })[0],
    );
    const dialog = await screen.findByRole('dialog', {
      name: 'End relationship with Beta organization?',
    });
    fireEvent.change(within(dialog).getByLabelText('End date'), {
      target: { value: '2026-12-31' },
    });
    await user.click(
      within(dialog).getByRole('button', { name: 'End relationship' }),
    );
    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/organizations/org_alpha/relationships?relationshipId=rel_1&effectiveTo=2026-12-31&rowVersion=1',
        expect.objectContaining({ method: 'DELETE' }),
      ),
    );
    expect(await screen.findByText('Relationship ended.')).toBeInTheDocument();
    expect(within(relationshipList).getAllByText(/ended/).length).toBeGreaterThan(0);
    expect(
      within(relationshipList).getAllByRole('button', {
        name: 'End relationship with Beta organization',
      }),
    ).toHaveLength(1);
  });

  it('shows relationship create conflict errors', async () => {
    const user = userEvent.setup();
    setupStructureFetch({
      mutateErrors: {
        relationshipCreate: {
          status: 409,
          error: 'An active relationship already exists for these organizations.',
        },
      },
    });
    renderStructurePage();
    await screen.findByRole('heading', { name: 'Organization relationships' });
    await user.selectOptions(
      screen.getByLabelText('Target organization'),
      'org_beta',
    );
    await user.click(screen.getByRole('button', { name: 'Add relationship' }));
    expect(
      await screen.findByRole('alert'),
    ).toHaveTextContent(
      'An active relationship already exists for these organizations.',
    );
  });

  it('hides unit management controls for read-only members', async () => {
    setupStructureFetch({ permissions: readOnlyPermissions });
    renderStructurePage();
    await screen.findByRole('list', { name: 'Organization units' });
    expect(
      screen.queryByRole('button', { name: 'Create unit' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Edit Operations' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Archive Operations' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Add relationship' }),
    ).not.toBeInTheDocument();
    expect(screen.queryByRole('combobox')).not.toBeInTheDocument();
  });
});

describe('OrganizationsPage structure navigation', () => {
  it('links the selected organization to the structure view', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/organizations') {
        return Promise.resolve(
          reply([organization('org_alpha', 'Alpha organization')]),
        );
      }
      if (url === '/api/invitations') {
        return Promise.resolve(reply([]));
      }
      if (/\/api\/organizations\/[^/]+\/members$/.test(url)) {
        return Promise.resolve(
          reply({
            organizationId: 'org_alpha',
            members: [
              {
                organizationId: 'org_alpha',
                userId: 'u_owner',
                displayName: 'Owner',
                loginName: 'owner',
                status: 'active',
                isOwner: true,
                roles: ['owner'],
              },
            ],
          }),
        );
      }
      if (/\/api\/organizations\/[^/]+\/invitations$/.test(url)) {
        return Promise.resolve(reply([]));
      }
      if (/\/api\/organizations\/[^/]+\/children$/.test(url)) {
        return Promise.resolve(
          reply({ organizationId: 'org_alpha', children: [] }),
        );
      }
      if (/\/api\/organizations\/[^/]+\/service-identities$/.test(url)) {
        return Promise.resolve(reply([]));
      }
      if (/\/api\/organizations\/[^/]+\/agents$/.test(url)) {
        return Promise.resolve(reply([]));
      }
      if (/\/api\/organizations\/[^/]+\/relationships$/.test(url)) {
        return Promise.resolve(
          reply({ organizationId: 'org_alpha', relationships: [] }),
        );
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    render(
      <SessionPermissionsProvider
        identity={{
          mode: 'Network',
          actor: 'owner',
          scopes: ['read', 'run', 'approve', 'admin'],
          permissions: ownerPermissions,
        }}
      >
        <OrganizationsPage />
      </SessionPermissionsProvider>,
    );
    const link = await screen.findByRole('link', { name: 'Open structure' });
    expect(link).toHaveAttribute(
      'href',
      '/organizations/org_alpha/structure',
    );
    expect(
      await screen.findByRole('heading', { name: 'Organization relationships' }),
    ).toBeInTheDocument();
  });

  it('switches relationship data when the active organization changes', async () => {
    const user = userEvent.setup();
    let organizations = [
      organization('org_alpha', 'Alpha organization'),
      organization('org_beta', 'Beta organization'),
    ];
    const relationship = (
      relationshipId: string,
      sourceOrganizationId: string,
      targetOrganizationId: string,
    ): TestRelationship => ({
      relationshipId,
      sourceOrganizationId,
      targetOrganizationId,
      relationshipType: 'partner',
      effectiveFrom: '2026-01-01',
      effectiveTo: null,
      status: 'active',
      notes: null,
      createdAt: timestamp,
      updatedAt: timestamp,
      rowVersion: 1,
    });
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      const base = url.split('?')[0];
      if (url === '/api/organizations' && method === 'GET') {
        return Promise.resolve(reply(organizations));
      }
      if (url === '/api/invitations') {
        return Promise.resolve(reply([]));
      }
      if (url === '/api/organizations/active' && method === 'PUT') {
        const body = JSON.parse(String(init?.body)) as {
          organizationId: string;
        };
        organizations = organizations.map((item) => ({
          ...item,
          isActive: item.organizationId === body.organizationId,
        }));
        return Promise.resolve(
          reply(
            organizations.find(
              (item) => item.organizationId === body.organizationId,
            ),
          ),
        );
      }
      if (/\/api\/organizations\/[^/]+\/members$/.test(base)) {
        return Promise.resolve(
          reply({
            organizationId: base.split('/')[3],
            members: [],
          }),
        );
      }
      if (/\/api\/organizations\/[^/]+\/invitations$/.test(base)) {
        return Promise.resolve(reply([]));
      }
      if (/\/api\/organizations\/[^/]+\/children$/.test(base)) {
        return Promise.resolve(
          reply({ organizationId: base.split('/')[3], children: [] }),
        );
      }
      if (/\/api\/organizations\/[^/]+\/service-identities$/.test(base)) {
        return Promise.resolve(reply([]));
      }
      if (/\/api\/organizations\/[^/]+\/agents$/.test(base)) {
        return Promise.resolve(reply([]));
      }
      if (base === '/api/organizations/org_alpha/relationships') {
        return Promise.resolve(
          reply({
            organizationId: 'org_alpha',
            relationships: [relationship('rel_alpha', 'org_alpha', 'org_beta')],
          }),
        );
      }
      if (base === '/api/organizations/org_beta/relationships') {
        return Promise.resolve(
          reply({
            organizationId: 'org_beta',
            relationships: [relationship('rel_beta', 'org_beta', 'org_alpha')],
          }),
        );
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    render(
      <SessionPermissionsProvider
        identity={{
          mode: 'Network',
          actor: 'owner',
          scopes: ['read', 'run', 'approve', 'admin'],
          permissions: ownerPermissions,
        }}
      >
        <OrganizationsPage />
      </SessionPermissionsProvider>,
    );

    const alphaList = await screen.findByRole('list', {
      name: 'Organization relationships',
    });
    expect(within(alphaList).getByText('Beta organization')).toBeInTheDocument();
    expect(
      within(alphaList).queryByText('Alpha organization'),
    ).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Make active' }));
    await waitFor(() => {
      const betaList = screen.getByRole('list', {
        name: 'Organization relationships',
      });
      expect(within(betaList).getByText('Alpha organization')).toBeInTheDocument();
      expect(
        within(betaList).queryByText('Beta organization'),
      ).not.toBeInTheDocument();
    });
  });
});
