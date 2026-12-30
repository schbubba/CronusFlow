import type {
  Organization,
  OrganizationParentSummary,
} from '../../api/client';
import {
  EmptyState,
  ErrorNotice,
  LoadingState,
} from '../../components/shared/Feedback';

export function OrganizationHierarchyChildren({
  organization,
  organizations,
  children,
  childrenLoading,
  childrenError,
  onRetryChildren,
  onSelectOrganization,
}: {
  organization: Organization;
  organizations: Organization[];
  children: OrganizationParentSummary[];
  childrenLoading: boolean;
  childrenError: string | null;
  onRetryChildren: () => void;
  onSelectOrganization?: (organizationId: string) => void;
}) {
  const visibleById = new Map(
    organizations.map((item) => [item.organizationId, item]),
  );

  return (
    <>
      <h3>Child organizations</h3>
      {childrenLoading ? (
        <LoadingState label="Loading child organizations…" />
      ) : childrenError ? (
        <ErrorNotice
          message={childrenError}
          title="Child organizations could not load"
          onRetry={onRetryChildren}
          retryLabel="Retry child organizations"
          retryBusy={childrenLoading}
        />
      ) : children.length === 0 ? (
        <EmptyState>This organization has no child organizations.</EmptyState>
      ) : (
        <>
          <ul
            className="list organization-children-list"
            aria-label="Direct child organizations"
          >
            {children.map((child) => {
              const visible = visibleById.get(child.organizationId) ?? null;
              return (
                <li key={child.organizationId} className="list-item">
                  <div>
                    <strong>{child.name}</strong>
                    <p className="muted">Status: {child.status}</p>
                    <p className="muted">
                      Organization ID: <code>{child.organizationId}</code>
                    </p>
                  </div>
                  {visible && onSelectOrganization && (
                    <div className="actions">
                      <button
                        type="button"
                        aria-label={`Manage child organization ${child.name}`}
                        onClick={() =>
                          onSelectOrganization(child.organizationId)
                        }
                      >
                        Manage
                      </button>
                    </div>
                  )}
                </li>
              );
            })}
          </ul>
          {organization.status !== 'removed' && (
            <p className="muted">
              Removal is blocked while this organization has direct child
              organizations. Move each child to another parent or remove it
              first.
            </p>
          )}
        </>
      )}
      <p className="muted">
        Child rows show only name, status and organization ID. They give no
        access to the child organization's projects, members or credentials.
      </p>
    </>
  );
}
