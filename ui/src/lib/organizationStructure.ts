import type {
  OrganizationUnit,
  OrganizationUnitTreeNode,
} from '../api/client';

export const ORGANIZATION_UNIT_TYPES = [
  { value: 'division', label: 'Division' },
  { value: 'department', label: 'Department' },
  { value: 'team', label: 'Team' },
  { value: 'branch', label: 'Branch' },
  { value: 'business_unit', label: 'Business unit' },
  { value: 'office', label: 'Office' },
  { value: 'other', label: 'Other' },
] as const;

export const ORGANIZATION_RELATIONSHIP_TYPES = [
  { value: 'corporate_parent', label: 'Corporate parent' },
  { value: 'affiliate', label: 'Affiliate' },
  { value: 'partner', label: 'Partner' },
  { value: 'supplier', label: 'Supplier' },
  { value: 'customer', label: 'Customer' },
  { value: 'other', label: 'Other' },
] as const;

export const unitTypeLabel = (value: string) =>
  ORGANIZATION_UNIT_TYPES.find((item) => item.value === value)?.label ?? value;

export const relationshipTypeLabel = (value: string) =>
  ORGANIZATION_RELATIONSHIP_TYPES.find((item) => item.value === value)
    ?.label ?? value;

export const todayDate = () => {
  const now = new Date();
  const month = String(now.getMonth() + 1).padStart(2, '0');
  const day = String(now.getDate()).padStart(2, '0');
  return `${now.getFullYear()}-${month}-${day}`;
};

export const flattenUnitTree = (
  nodes: OrganizationUnitTreeNode[],
): OrganizationUnit[] => {
  const result: OrganizationUnit[] = [];
  const visit = (node: OrganizationUnitTreeNode) => {
    const { children: _children, ...unit } = node;
    result.push(unit);
    for (const child of node.children) {
      visit(child);
    }
  };
  for (const node of nodes) {
    visit(node);
  }
  return result;
};

export const descendantUnitIds = (
  nodes: OrganizationUnitTreeNode[],
  unitId: string,
): Set<string> => {
  const result = new Set<string>([unitId]);
  const find = (list: OrganizationUnitTreeNode[]): OrganizationUnitTreeNode | null => {
    for (const node of list) {
      if (node.unitId === unitId) {
        return node;
      }
      const nested = find(node.children);
      if (nested !== null) {
        return nested;
      }
    }
    return null;
  };
  const visit = (node: OrganizationUnitTreeNode) => {
    result.add(node.unitId);
    for (const child of node.children) {
      visit(child);
    }
  };
  const match = find(nodes);
  if (match !== null) {
    visit(match);
  }
  return result;
};

