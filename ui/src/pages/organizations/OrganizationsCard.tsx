import type { Organization } from '../../api/client';
import { BusyButton, EmptyState } from '../../components/shared/Feedback';
import {
  buildOrganizationHierarchy,
  type OrganizationHierarchyNode,
} from '../../lib/organizationHierarchy';

function OrganizationTreeList({
  nodes,
  selectedId,
  busy,
  onSwitch,
  onSelect,
  parentName,
}: {
  nodes: OrganizationHierarchyNode<Organization>[];
  selectedId: string | null;
  busy: string | null;
  onSwitch: (organization: Organization) => Promise<void>;
  onSelect: (organizationId: string | null) => void;
  parentName?: string;
}) {
  return (
    <ul
      className={
        parentName === undefined
          ? 'list organization-list'
          : 'list organization-child-list'
      }
      aria-label={
        parentName === undefined
          ? 'Your organizations list'
          : `Child organizations of ${parentName}`
      }
    >
      {nodes.map((node) => {
        const organization = node.organization;
        return (
          <li
            key={organization.organizationId}
            className="list-item organization-tree-item"
          >
            <div className="organization-row">
              <div>
                <strong>{organization.name}</strong>
                <p className="muted">
                  {organization.status}
                  {organization.description
                    ? ` — ${organization.description}`
                    : ''}
                </p>
                <p className="muted">
                  Roles:{' '}
                  {organization.roles.length > 0
                    ? organization.roles.join(', ')
                    : 'none'}
                </p>
              </div>
              <div className="actions">
                {organization.isActive && (
                  <span className="badge">Active</span>
                )}
                {organization.status === 'active' &&
                  !organization.isActive && (
                    <BusyButton
                      busy={
                        busy === `switch:${organization.organizationId}`
                      }
                      busyLabel="Switching…"
                      onClick={() => void onSwitch(organization)}
                    >
                      Make active
                    </BusyButton>
                  )}
                <button
                  type="button"
                  className={
                    organization.organizationId === selectedId
                      ? 'primary'
                      : undefined
                  }
                  onClick={() => onSelect(organization.organizationId)}
                >
                  {organization.organizationId === selectedId
                    ? 'Selected'
                    : 'Manage'}
                </button>
              </div>
            </div>
            {node.children.length > 0 && (
              <OrganizationTreeList
                nodes={node.children}
                selectedId={selectedId}
                busy={busy}
                onSwitch={onSwitch}
                onSelect={onSelect}
                parentName={organization.name}
              />
            )}
          </li>
        );
      })}
    </ul>
  );
}

export function OrganizationsCard({
  organizations,
  selectedId,
  busy,
  onSwitch,
  onSelect,
}: {
  organizations: Organization[];
  selectedId: string | null;
  busy: string | null;
  onSwitch: (organization: Organization) => Promise<void>;
  onSelect: (organizationId: string | null) => void;
}) {
  const hierarchy = buildOrganizationHierarchy(organizations);
  return (
    <section className="card" aria-labelledby="organizations-heading">
      <h2 id="organizations-heading" tabIndex={-1}>
        Your organizations
      </h2>
      {organizations.length === 0 ? (
        <EmptyState>
          You do not have access to any organizations. Accept a pending invitation
          above, or create an organization below if your role allows.
        </EmptyState>
      ) : (
        <OrganizationTreeList
          nodes={hierarchy}
          selectedId={selectedId}
          busy={busy}
          onSwitch={onSwitch}
          onSelect={onSelect}
        />
      )}
    </section>
  );
}
