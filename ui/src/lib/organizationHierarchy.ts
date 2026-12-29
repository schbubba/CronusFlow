import { ApiError } from '../api/client';
import { errorMessage } from './format';

export interface HierarchyOrganization {
  organizationId: string;
  parentOrganizationId?: string | null;
}

export interface OrganizationHierarchyNode<T extends HierarchyOrganization> {
  organization: T;
  depth: number;
  children: OrganizationHierarchyNode<T>[];
}

export interface FlatOrganizationHierarchyItem<T extends HierarchyOrganization> {
  organization: T;
  depth: number;
}

function resolveVisibleParentId<T extends HierarchyOrganization>(
  organization: T,
  byId: Map<string, T>,
): string | null {
  const parentId = organization.parentOrganizationId;
  if (
    !parentId ||
    parentId === organization.organizationId ||
    !byId.has(parentId)
  ) {
    return null;
  }
  const seen = new Set<string>([organization.organizationId]);
  let cursor: string | null = parentId;
  while (cursor !== null) {
    if (seen.has(cursor)) {
      return null;
    }
    seen.add(cursor);
    const parent = byId.get(cursor);
    const next = parent?.parentOrganizationId ?? null;
    if (!next || !byId.has(next) || next === cursor) {
      break;
    }
    cursor = next;
  }
  return parentId;
}

export function buildOrganizationHierarchy<T extends HierarchyOrganization>(
  organizations: T[],
): OrganizationHierarchyNode<T>[] {
  const byId = new Map(
    organizations.map((organization) => [organization.organizationId, organization]),
  );
  const nodes = new Map<string, OrganizationHierarchyNode<T>>();
  for (const organization of organizations) {
    nodes.set(organization.organizationId, {
      organization,
      depth: 0,
      children: [],
    });
  }
  const roots: OrganizationHierarchyNode<T>[] = [];
  for (const organization of organizations) {
    const node = nodes.get(organization.organizationId)!;
    const parentId = resolveVisibleParentId(organization, byId);
    const parentNode = parentId ? nodes.get(parentId) : undefined;
    if (parentNode) {
      parentNode.children.push(node);
    } else {
      roots.push(node);
    }
  }
  const assignDepth = (node: OrganizationHierarchyNode<T>, depth: number) => {
    node.depth = depth;
    for (const child of node.children) {
      assignDepth(child, depth + 1);
    }
  };
  for (const root of roots) {
    assignDepth(root, 0);
  }
  return roots;
}

export function flattenOrganizationHierarchy<T extends HierarchyOrganization>(
  organizations: T[],
): FlatOrganizationHierarchyItem<T>[] {
  const flattened: FlatOrganizationHierarchyItem<T>[] = [];
  const visit = (nodes: OrganizationHierarchyNode<T>[]) => {
    for (const node of nodes) {
      flattened.push({ organization: node.organization, depth: node.depth });
      visit(node.children);
    }
  };
  visit(buildOrganizationHierarchy(organizations));
  return flattened;
}

export function organizationOptionLabel(name: string, depth: number): string {
  return depth > 0 ? `${'\u00a0\u00a0'.repeat(depth)}${name}` : name;
}

function sharedForbiddenMessage(cause: ApiError): string | null {
  const shared = errorMessage(cause);
  return shared !== cause.message ? shared : null;
}

export function hierarchyChildrenErrorMessage(cause: unknown): string {
  if (cause instanceof ApiError) {
    if (cause.status === 403) {
      return (
        sharedForbiddenMessage(cause) ??
        'Reading child organizations needs organization.read on this organization.'
      );
    }
    if (cause.status === 404) {
      return 'This organization was not found, was removed, or is not visible to your session.';
    }
  }
  return errorMessage(cause);
}

export function hierarchyParentActionErrorMessage(
  cause: unknown,
  action: 'set' | 'clear',
): string {
  if (cause instanceof ApiError) {
    if (cause.status === 403) {
      const shared = sharedForbiddenMessage(cause);
      if (shared !== null) {
        return shared;
      }
      return action === 'set'
        ? 'Changing a parent needs organization.update on both this organization and the proposed parent organization, and a human session.'
        : 'Clearing a parent needs organization.update on this organization and a human session.';
    }
    if (cause.status === 404) {
      return action === 'set'
        ? 'This organization or the proposed parent organization was not found or is not visible to your session.'
        : 'This organization was not found or is not visible to your session.';
    }
    if (cause.status === 409) {
      return cause.message &&
        cause.message !== 'Request failed with status 409.'
        ? cause.message
        : 'The parent change was refused. The child and parent must be active, the change must not create a cycle, and a path can contain at most 8 organizations.';
    }
    if (cause.status === 503) {
      return 'The audit store is not available. The parent was not changed. Try again when the audit store is available.';
    }
  }
  return errorMessage(cause);
}
