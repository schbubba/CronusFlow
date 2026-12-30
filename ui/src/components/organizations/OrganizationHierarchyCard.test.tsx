import { describe, expect, it, vi } from 'vitest';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { Organization, OrganizationParentSummary } from '../../api/client';
import { OrganizationHierarchyCard } from './OrganizationHierarchyCard';

const timestamp = '2026-12-29T00:00:00Z';
const ownerPermissions = [
  'organization.read',
  'organization.update',
  'organization.remove',
];

function organization(
  organizationId: string,
  name: string,
  overrides: Partial<Organization> = {},
): Organization {
  return {
    organizationId,
    name,
    description: null,
    ownerUserId: 'u_owner',
    status: 'active',
    isActive: false,
    roles: ['owner'],
    permissions: ownerPermissions,
    createdAt: timestamp,
    updatedAt: timestamp,
    ...overrides,
  };
}

const parentSummary: OrganizationParentSummary = {
  organizationId: 'org_parent',
  name: 'Parent organization',
  status: 'active',
};

function renderCard(
  overrides: Partial<React.ComponentProps<typeof OrganizationHierarchyCard>> = {},
) {
  const props: React.ComponentProps<typeof OrganizationHierarchyCard> = {
    organization: organization('org_child', 'Child organization', {
      parentOrganizationId: 'org_parent',
      parent: parentSummary,
    }),
    organizations: [
      organization('org_parent', 'Parent organization'),
      organization('org_child', 'Child organization', {
        parentOrganizationId: 'org_parent',
        parent: parentSummary,
      }),
    ],
    children: [],
    childrenLoading: false,
    childrenError: null,
    busy: null,
    onRetryChildren: vi.fn(),
    onSetParent: vi.fn().mockResolvedValue({ ok: true }),
    onClearParent: vi.fn().mockResolvedValue({ ok: true }),
    onSelectOrganization: vi.fn(),
    ...overrides,
  };
  return { ...render(<OrganizationHierarchyCard {...props} />), props };
}

describe('OrganizationHierarchyCard', () => {
  it('shows parent and child metadata with accessible lists and visible-only links', async () => {
    const user = userEvent.setup();
    const { props } = renderCard({
      children: [
        {
          organizationId: 'org_visible_child',
          name: 'Visible child',
          status: 'active',
        },
        {
          organizationId: 'org_hidden_child',
          name: 'Hidden child',
          status: 'disabled',
        },
      ],
      organizations: [
        organization('org_parent', 'Parent organization'),
        organization('org_child', 'Child organization', {
          parentOrganizationId: 'org_parent',
          parent: parentSummary,
        }),
        organization('org_visible_child', 'Visible child', {
          parentOrganizationId: 'org_child',
        }),
      ],
    });

    const region = screen.getByRole('region', { name: 'Hierarchy' });
    expect(
      within(region).getByRole('heading', { name: 'Parent organization', level: 3 }),
    ).toBeInTheDocument();
    expect(within(region).getAllByText('Parent organization').length).toBeGreaterThan(0);
    expect(within(region).getByText('active')).toBeInTheDocument();
    expect(within(region).getByText('org_parent')).toBeInTheDocument();
    expect(
      within(region).getByText(
        /Hierarchy links are grouping metadata only\. They give no roles, membership, projects, runs, artifacts or credentials/,
      ),
    ).toBeInTheDocument();

    await user.click(
      within(region).getByRole('button', {
        name: 'Manage parent organization',
      }),
    );
    expect(props.onSelectOrganization).toHaveBeenCalledWith('org_parent');

    const childList = within(region).getByRole('list', {
      name: 'Direct child organizations',
    });
    const childItems = within(childList).getAllByRole('listitem');
    expect(childItems).toHaveLength(2);
    expect(within(childItems[0]).getByText('Visible child')).toBeInTheDocument();
    expect(within(childItems[0]).getByText('org_visible_child')).toBeInTheDocument();
    await user.click(
      within(childItems[0]).getByRole('button', {
        name: 'Manage child organization Visible child',
      }),
    );
    expect(props.onSelectOrganization).toHaveBeenCalledWith('org_visible_child');
    expect(within(childItems[1]).getByText('Hidden child')).toBeInTheDocument();
    expect(within(childItems[1]).getByText(/Status: disabled/)).toBeInTheDocument();
    expect(
      within(childItems[1]).queryByRole('button'),
    ).not.toBeInTheDocument();
    expect(
      within(region).getByText(
        /Removal is blocked while this organization has direct child organizations/,
      ),
    ).toBeInTheDocument();
    expect(
      within(region).getByText(
        /Child rows show only name, status and organization ID\. They give no access to the child organization's projects, members or credentials/,
      ),
    ).toBeInTheDocument();
  });

  it('hides parent actions without organization.update and explains both permissions', () => {
    renderCard({
      organization: organization('org_child', 'Child organization', {
        parentOrganizationId: 'org_parent',
        parent: parentSummary,
        permissions: ['organization.read'],
      }),
      children: [
        {
          organizationId: 'org_visible_child',
          name: 'Visible child',
          status: 'active',
        },
      ],
    });

    expect(
      screen.queryByRole('button', { name: 'Change parent' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Clear parent' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('combobox', { name: 'Parent organization' }),
    ).not.toBeInTheDocument();
    expect(
      screen.getByText(
        /Setting or moving a parent needs organization\.update on both this organization and the proposed parent organization/,
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        /Clearing a parent needs organization\.update on this organization/,
      ),
    ).toBeInTheDocument();
    expect(screen.getByText('Visible child')).toBeInTheDocument();
  });

  it('supports keyboard edit, save, cancel and clear with disabled candidate explanations', async () => {
    const user = userEvent.setup();
    const child = organization('org_child', 'Child organization', {
      parentOrganizationId: 'org_parent',
      parent: parentSummary,
    });
    const { props } = renderCard({
      organization: child,
      organizations: [
        organization('org_parent', 'Parent organization'),
        child,
        organization('org_parent_b', 'Parent B'),
        organization('org_disabled', 'Disabled parent', {
          status: 'disabled',
        }),
        organization('org_readonly', 'Read-only parent', {
          permissions: ['organization.read'],
        }),
        organization('org_visible_child', 'Visible child', {
          parentOrganizationId: 'org_child',
        }),
      ],
      children: [
        {
          organizationId: 'org_visible_child',
          name: 'Visible child',
          status: 'active',
        },
      ],
    });

    const changeButton = screen.getByRole('button', { name: 'Change parent' });
    changeButton.focus();
    await user.keyboard('{Enter}');

    const select = screen.getByRole('combobox', {
      name: 'Parent organization',
    });
    expect(select).toHaveFocus();
    expect(select).toHaveValue('org_parent');
    expect(
      screen.getByRole('option', { name: 'Parent organization (current parent)' }),
    ).toBeInTheDocument();
    expect(
      screen.getByRole('option', { name: 'Disabled parent (status: disabled)' }),
    ).toBeDisabled();
    expect(
      screen.getByRole('option', {
        name: 'Read-only parent (needs organization.update)',
      }),
    ).toBeDisabled();
    expect(
      screen.getByRole('option', { name: 'Visible child (direct child)' }),
    ).toBeDisabled();

    await user.selectOptions(select, 'org_parent_b');
    await user.tab();
    const save = screen.getByRole('button', { name: 'Save parent' });
    expect(save).toHaveFocus();
    await user.keyboard('{Enter}');

    expect(props.onSetParent).toHaveBeenCalledWith('org_parent_b');
    expect(
      await screen.findByText('Parent organization changed to Parent B.'),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('combobox', { name: 'Parent organization' }),
    ).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Change parent' })).toHaveFocus();

    await user.click(screen.getByRole('button', { name: 'Change parent' }));
    await user.selectOptions(
      screen.getByRole('combobox', { name: 'Parent organization' }),
      'org_parent_b',
    );
    await user.keyboard('{Escape}');
    expect(
      screen.queryByRole('combobox', { name: 'Parent organization' }),
    ).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Change parent' })).toHaveFocus();

    await user.click(screen.getByRole('button', { name: 'Change parent' }));
    await user.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(
      screen.queryByRole('combobox', { name: 'Parent organization' }),
    ).not.toBeInTheDocument();
    expect(props.onSetParent).toHaveBeenCalledTimes(1);

    const clear = screen.getByRole('button', { name: 'Clear parent' });
    clear.focus();
    await user.keyboard('{Enter}');
    expect(props.onClearParent).toHaveBeenCalledTimes(1);
    expect(
      await screen.findByText(
        'Parent organization cleared. This organization is now a root organization.',
      ),
    ).toBeInTheDocument();
  });

  it('keeps the selected parent on error and shows the returned message', async () => {
    const user = userEvent.setup();
    const onSetParent = vi
      .fn()
      .mockResolvedValue({ ok: false, message: 'The parent change would create a cycle.' });
    renderCard({
      organization: organization('org_child', 'Child organization'),
      organizations: [
        organization('org_child', 'Child organization'),
        organization('org_parent', 'Parent organization'),
      ],
      onSetParent,
    });

    await user.click(screen.getByRole('button', { name: 'Set parent' }));
    const select = screen.getByRole('combobox', {
      name: 'Parent organization',
    });
    await user.selectOptions(select, 'org_parent');
    await user.click(screen.getByRole('button', { name: 'Save parent' }));

    expect(
      await screen.findByText('The parent change would create a cycle.'),
    ).toBeInTheDocument();
    expect(screen.getByText('Parent organization not changed')).toBeInTheDocument();
    expect(select).toHaveValue('org_parent');
    expect(
      screen.getByRole('button', { name: 'Save parent' }),
    ).toBeInTheDocument();
  });

  it('closes the parent editor when the change succeeds but the list reload fails', async () => {
    const user = userEvent.setup();
    const onSetParent = vi.fn().mockResolvedValue({
      ok: false,
      changed: true,
      message:
        'The parent changed, but the organization list did not reload. Reload organizations to see the current state.',
    });
    renderCard({
      organization: organization('org_child', 'Child organization'),
      organizations: [
        organization('org_child', 'Child organization'),
        organization('org_parent', 'Parent organization'),
      ],
      onSetParent,
    });

    await user.click(screen.getByRole('button', { name: 'Set parent' }));
    await user.selectOptions(
      screen.getByRole('combobox', { name: 'Parent organization' }),
      'org_parent',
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
    expect(screen.getByRole('button', { name: 'Set parent' })).toHaveFocus();
    expect(onSetParent).toHaveBeenCalledTimes(1);
  });

  it('shows disabled child recovery and local organization restrictions', () => {
    const { rerender, props } = renderCard({
      organization: organization('org_child', 'Child organization', {
        status: 'disabled',
        parentOrganizationId: 'org_parent',
        parent: parentSummary,
      }),
    });

    expect(
      screen.queryByRole('button', { name: 'Change parent' }),
    ).not.toBeInTheDocument();
    expect(
      screen.getByText(
        /Only active organizations can set or move a parent\. This organization can still clear its parent/,
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: 'Clear parent' }),
    ).toBeInTheDocument();

    rerender(
      <OrganizationHierarchyCard
        {...props}
        organization={organization('org_local', 'Local organization')}
        organizations={[organization('org_local', 'Local organization')]}
      />,
    );
    expect(
      screen.getByText('The local organization cannot have a parent.'),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Set parent' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Clear parent' }),
    ).not.toBeInTheDocument();

    rerender(
      <OrganizationHierarchyCard
        {...props}
        organization={organization('org_child', 'Removed organization', {
          status: 'removed',
          parentOrganizationId: 'org_parent',
          parent: parentSummary,
        })}
      />,
    );
    expect(
      screen.getByText('A removed organization cannot change its parent.'),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Change parent' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Clear parent' }),
    ).not.toBeInTheDocument();
  });

  it('shows a child loading state before the list is ready', () => {
    renderCard({ childrenLoading: true });

    expect(
      screen.getByText('Loading child organizations…'),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('list', { name: 'Direct child organizations' }),
    ).not.toBeInTheDocument();
  });

  it('retries child loading errors and announces empty child lists', async () => {
    const user = userEvent.setup();
    const onRetryChildren = vi.fn();
    const { rerender, props } = renderCard({
      childrenError:
        'This organization was not found, was removed, or is not visible to your session.',
      onRetryChildren,
    });

    expect(
      screen.getByText('Child organizations could not load'),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        'This organization was not found, was removed, or is not visible to your session.',
      ),
    ).toBeInTheDocument();
    await user.click(
      screen.getByRole('button', { name: 'Retry child organizations' }),
    );
    expect(onRetryChildren).toHaveBeenCalledTimes(1);

    rerender(
      <OrganizationHierarchyCard
        {...props}
        childrenError={null}
        children={[]}
      />,
    );
    expect(
      screen.getByText('This organization has no child organizations.'),
    ).toBeInTheDocument();
  });
});
