import type {
  Organization,
  OrganizationParentSummary,
} from '../../api/client';
import { OrganizationHierarchyChildren } from './OrganizationHierarchyChildren';
import { OrganizationHierarchyParentEditor } from './OrganizationHierarchyParentEditor';
import type { HierarchyActionResult } from './useOrganizationHierarchy';

export function OrganizationHierarchyCard({
  organization,
  organizations,
  children,
  childrenLoading,
  childrenError,
  busy,
  onRetryChildren,
  onSetParent,
  onClearParent,
  onSelectOrganization,
}: {
  organization: Organization;
  organizations: Organization[];
  children: OrganizationParentSummary[];
  childrenLoading: boolean;
  childrenError: string | null;
  busy: 'set-parent' | 'clear-parent' | null;
  onRetryChildren: () => void;
  onSetParent: (parentOrganizationId: string) => Promise<HierarchyActionResult>;
  onClearParent: () => Promise<HierarchyActionResult>;
  onSelectOrganization?: (organizationId: string) => void;
}) {
  return (
    <section className="card" aria-labelledby="hierarchy-heading">
      <h2 id="hierarchy-heading" tabIndex={-1}>
        Hierarchy
      </h2>
      <p className="muted">
        Hierarchy links are grouping metadata only. They give no roles,
        membership, projects, runs, artifacts or credentials in another
        organization.
      </p>

      <OrganizationHierarchyParentEditor
        organization={organization}
        organizations={organizations}
        children={children}
        busy={busy}
        onSetParent={onSetParent}
        onClearParent={onClearParent}
        onSelectOrganization={onSelectOrganization}
      />

      <OrganizationHierarchyChildren
        organization={organization}
        organizations={organizations}
        children={children}
        childrenLoading={childrenLoading}
        childrenError={childrenError}
        onRetryChildren={onRetryChildren}
        onSelectOrganization={onSelectOrganization}
      />
    </section>
  );
}
