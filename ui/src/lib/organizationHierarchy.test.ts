import { describe, expect, it } from 'vitest';
import { ApiError } from '../api/client';
import {
  buildOrganizationHierarchy,
  flattenOrganizationHierarchy,
  hierarchyChildrenErrorMessage,
  hierarchyParentActionErrorMessage,
  organizationOptionLabel,
} from './organizationHierarchy';

type Item = { organizationId: string; parentOrganizationId?: string | null };

const item = (
  organizationId: string,
  parentOrganizationId: string | null = null,
): Item => ({ organizationId, parentOrganizationId });

describe('organizationHierarchy', () => {
  it('builds a nested tree and flattens it depth first', () => {
    const organizations = [
      item('org_root'),
      item('org_second_root'),
      item('org_child', 'org_root'),
      item('org_grandchild', 'org_child'),
    ];

    const tree = buildOrganizationHierarchy(organizations);

    expect(tree.map((node) => node.organization.organizationId)).toEqual([
      'org_root',
      'org_second_root',
    ]);
    expect(tree[0].children.map((node) => node.organization.organizationId)).toEqual([
      'org_child',
    ]);
    expect(tree[0].children[0].depth).toBe(1);
    expect(tree[0].children[0].children[0].depth).toBe(2);

    expect(
      flattenOrganizationHierarchy(organizations).map((entry) => [
        entry.organization.organizationId,
        entry.depth,
      ]),
    ).toEqual([
      ['org_root', 0],
      ['org_child', 1],
      ['org_grandchild', 2],
      ['org_second_root', 0],
    ]);
  });

  it('shows a child at root level when its parent is not visible', () => {
    const flattened = flattenOrganizationHierarchy([
      item('org_child', 'org_hidden'),
      item('org_root'),
    ]);

    expect(flattened.map((entry) => entry.organization.organizationId)).toEqual([
      'org_child',
      'org_root',
    ]);
    expect(flattened[0].depth).toBe(0);
  });

  it('keeps every organization once when parent data contains a cycle or self link', () => {
    const flattened = flattenOrganizationHierarchy([
      item('org_a', 'org_b'),
      item('org_b', 'org_a'),
      item('org_self', 'org_self'),
      item('org_root'),
    ]);

    expect(flattened.map((entry) => entry.organization.organizationId).sort()).toEqual(
      ['org_a', 'org_b', 'org_root', 'org_self'],
    );
    expect(flattened.every((entry) => entry.depth === 0)).toBe(true);
  });

  it('indents selector labels by depth without changing the name', () => {
    expect(organizationOptionLabel('Root', 0)).toBe('Root');
    expect(organizationOptionLabel('Child', 2)).toBe('\u00a0\u00a0\u00a0\u00a0Child');
  });

  it('maps hierarchy failures to clear messages', () => {
    expect(hierarchyChildrenErrorMessage(new ApiError('Forbidden.', 403))).toBe(
      'Reading child organizations needs organization.read on this organization.',
    );
    expect(hierarchyChildrenErrorMessage(new ApiError('Not found.', 404))).toBe(
      'This organization was not found, was removed, or is not visible to your session.',
    );
    expect(
      hierarchyParentActionErrorMessage(new ApiError('Forbidden.', 403), 'set'),
    ).toBe(
      'Changing a parent needs organization.update on both this organization and the proposed parent organization, and a human session.',
    );
    expect(
      hierarchyParentActionErrorMessage(new ApiError('Forbidden.', 403), 'clear'),
    ).toBe(
      'Clearing a parent needs organization.update on this organization and a human session.',
    );
    expect(
      hierarchyParentActionErrorMessage(new ApiError('Not found.', 404), 'set'),
    ).toBe(
      'This organization or the proposed parent organization was not found or is not visible to your session.',
    );
    expect(
      hierarchyParentActionErrorMessage(
        new ApiError('The parent change would create a cycle.', 409),
        'set',
      ),
    ).toBe('The parent change would create a cycle.');
    expect(
      hierarchyParentActionErrorMessage(
        new ApiError('The parent change would exceed the maximum organization hierarchy depth of 8.', 409),
        'set',
      ),
    ).toBe(
      'The parent change would exceed the maximum organization hierarchy depth of 8.',
    );
    expect(
      hierarchyParentActionErrorMessage(
        new ApiError('Request failed with status 409.', 409),
        'set',
      ),
    ).toContain('at most 8 organizations');
    expect(
      hierarchyParentActionErrorMessage(
        new ApiError('The audit store is not available.', 503),
        'clear',
      ),
    ).toBe(
      'The audit store is not available. The parent was not changed. Try again when the audit store is available.',
    );
    expect(
      hierarchyParentActionErrorMessage(
        new ApiError('A valid CSRF token is required.', 403),
        'set',
      ),
    ).toBe(
      'The host could not verify this change because the security token was missing or expired. Reload the page and sign in again.',
    );
    expect(
      hierarchyChildrenErrorMessage(
        new ApiError('A valid CSRF token is required.', 403),
      ),
    ).toBe(
      'The host could not verify this change because the security token was missing or expired. Reload the page and sign in again.',
    );
  });
});
