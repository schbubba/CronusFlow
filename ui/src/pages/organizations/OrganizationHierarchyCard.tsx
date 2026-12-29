import { useEffect, useRef, useState } from 'react';
import type {
  Organization,
  OrganizationParentSummary,
} from '../../api/client';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
} from '../../components/Feedback';
import type { HierarchyActionResult } from './useOrganizationHierarchy';

function candidateUnavailableReason(
  candidate: Organization,
  directChildIds: Set<string>,
): string | null {
  if (candidate.status !== 'active') {
    return candidate.status === 'removed' ? 'removed' : `status: ${candidate.status}`;
  }
  if (!candidate.permissions.includes('organization.update')) {
    return 'needs organization.update';
  }
  if (directChildIds.has(candidate.organizationId)) {
    return 'direct child';
  }
  return null;
}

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
  const [editing, setEditing] = useState(false);
  const [parentDraft, setParentDraft] = useState(
    organization.parentOrganizationId ?? '',
  );
  const [actionError, setActionError] = useState<{
    title: string;
    message: string;
  } | null>(null);
  const [actionNotice, setActionNotice] = useState<string | null>(null);
  const editButtonRef = useRef<HTMLButtonElement>(null);
  const selectRef = useRef<HTMLSelectElement>(null);
  const restoreFocus = useRef(false);

  useEffect(() => {
    setEditing(false);
    setParentDraft(organization.parentOrganizationId ?? '');
    setActionError(null);
    setActionNotice(null);
  }, [organization.organizationId]);

  useEffect(() => {
    if (!editing) {
      setParentDraft(organization.parentOrganizationId ?? '');
    }
  }, [organization.parentOrganizationId, editing]);

  useEffect(() => {
    if (editing) {
      selectRef.current?.focus();
    } else if (restoreFocus.current) {
      restoreFocus.current = false;
      editButtonRef.current?.focus();
    }
  }, [editing]);

  const canUpdate = organization.permissions.includes('organization.update');
  const isLocal = organization.organizationId === 'org_local';
  const isRemoved = organization.status === 'removed';
  const canSetParent =
    canUpdate && !isLocal && organization.status === 'active';
  const parentId =
    organization.parentOrganizationId ??
    organization.parent?.organizationId ??
    null;
  const canClearParent = canUpdate && parentId !== null && !isRemoved;
  const failureTitle = (changed?: boolean) =>
    changed
      ? 'Parent organization changed, reload failed'
      : 'Parent organization not changed';
  const visibleById = new Map(
    organizations.map((item) => [item.organizationId, item]),
  );
  const parentVisible = parentId ? visibleById.get(parentId) ?? null : null;
  const parentInfo: OrganizationParentSummary | null = parentId
    ? organization.parent ??
      (parentVisible
        ? {
            organizationId: parentVisible.organizationId,
            name: parentVisible.name,
            status: parentVisible.status,
          }
        : {
            organizationId: parentId,
            name: parentId,
            status: 'unknown',
          })
    : null;
  const directChildIds = new Set(
    children.map((child) => child.organizationId),
  );
  const candidates = organizations.filter(
    (item) => item.organizationId !== organization.organizationId,
  );
  const selectedCandidate =
    candidates.find(
      (candidate) => candidate.organizationId === parentDraft,
    ) ?? null;
  const draftUnavailableReason =
    selectedCandidate === null
      ? null
      : candidateUnavailableReason(selectedCandidate, directChildIds);
  const draftIsValid =
    selectedCandidate !== null && draftUnavailableReason === null;

  const cancelEditing = () => {
    restoreFocus.current = true;
    setEditing(false);
    setParentDraft(organization.parentOrganizationId ?? '');
    setActionError(null);
  };

  const submitParent = async () => {
    if (!draftIsValid || !selectedCandidate) {
      return;
    }
    setActionError(null);
    setActionNotice(null);
    const result = await onSetParent(selectedCandidate.organizationId);
    if (result.ok) {
      restoreFocus.current = true;
      setEditing(false);
      setActionNotice(
        `Parent organization changed to ${selectedCandidate.name}.`,
      );
    } else {
      setActionError({
        title: failureTitle(result.changed),
        message: result.message,
      });
    }
  };

  const clearParent = async () => {
    setActionError(null);
    setActionNotice(null);
    const result = await onClearParent();
    if (result.ok) {
      setActionNotice(
        'Parent organization cleared. This organization is now a root organization.',
      );
    } else {
      setActionError({
        title: failureTitle(result.changed),
        message: result.message,
      });
    }
  };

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

      <h3>Parent organization</h3>
      {parentInfo ? (
        <>
          <dl className="facts">
            <dt>Name</dt>
            <dd>{parentInfo.name}</dd>
            <dt>Status</dt>
            <dd>{parentInfo.status}</dd>
            <dt>Organization ID</dt>
            <dd>
              <code>{parentInfo.organizationId}</code>
            </dd>
          </dl>
          {parentVisible && onSelectOrganization && (
            <div className="actions">
              <button
                type="button"
                onClick={() =>
                  onSelectOrganization(parentInfo.organizationId)
                }
              >
                Manage parent organization
              </button>
            </div>
          )}
        </>
      ) : (
        <p className="muted">
          This organization is a root organization. It has no parent.
        </p>
      )}

      {!canUpdate && (
        <PermissionDenied>
          You can read hierarchy metadata for this organization. Setting or
          moving a parent needs organization.update on both this organization
          and the proposed parent organization. Clearing a parent needs
          organization.update on this organization.
        </PermissionDenied>
      )}
      {canUpdate && isLocal && (
        <p className="muted">The local organization cannot have a parent.</p>
      )}
      {canUpdate && isRemoved && (
        <p className="muted">
          A removed organization cannot change its parent.
        </p>
      )}
      {canUpdate &&
        !isLocal &&
        !isRemoved &&
        organization.status !== 'active' && (
          <p className="muted">
            Only active organizations can set or move a parent. This
            organization can still clear its parent.
          </p>
        )}

      {actionError && (
        <ErrorNotice
          message={actionError.message}
          title={actionError.title}
        />
      )}
      {actionNotice && (
        <p className="notice" role="status">
          {actionNotice}
        </p>
      )}

      {canUpdate && editing && (
        <form
          className="organization-parent-form"
          onSubmit={(event) => {
            event.preventDefault();
            void submitParent();
          }}
          onKeyDown={(event) => {
            if (event.key === 'Escape' && busy === null) {
              event.preventDefault();
              cancelEditing();
            }
          }}
        >
          <label className="field">
            <span>Parent organization</span>
            <select
              ref={selectRef}
              value={parentDraft}
              disabled={busy !== null}
              onChange={(event) => {
                setParentDraft(event.target.value);
                setActionError(null);
              }}
            >
              <option value="" disabled>
                Select a parent organization
              </option>
              {candidates.map((candidate) => {
                const reason = candidateUnavailableReason(
                  candidate,
                  directChildIds,
                );
                const current =
                  candidate.organizationId ===
                  organization.parentOrganizationId;
                return (
                  <option
                    key={candidate.organizationId}
                    value={candidate.organizationId}
                    disabled={reason !== null}
                  >
                    {candidate.name}
                    {reason !== null
                      ? ` (${reason})`
                      : current
                        ? ' (current parent)'
                        : ''}
                  </option>
                );
              })}
            </select>
          </label>
          <p className="muted">
            Both this organization and the parent organization must be active,
            and you need organization.update on both. The path can contain at
            most 8 organizations.
          </p>
          {candidates.length === 0 && (
            <p className="muted">
              No other visible organization is available to choose as a parent.
            </p>
          )}
          {candidates.length > 0 && !draftIsValid && (
            <p className="muted">
              Choose an active visible organization where you have
              organization.update. Unavailable choices are marked in the list.
            </p>
          )}
          <div className="actions">
            <BusyButton
              type="submit"
              className="primary"
              busy={busy === 'set-parent'}
              busyLabel="Saving…"
              disabled={!draftIsValid || busy !== null}
            >
              Save parent
            </BusyButton>
            <BusyButton
              onClick={cancelEditing}
              disabled={busy !== null}
            >
              Cancel
            </BusyButton>
          </div>
        </form>
      )}

      {canUpdate && !editing && (
        <div className="actions">
          {canSetParent && (
            <button
              ref={editButtonRef}
              type="button"
              onClick={() => {
                setActionError(null);
                setActionNotice(null);
                setParentDraft(organization.parentOrganizationId ?? '');
                setEditing(true);
              }}
            >
              {parentInfo ? 'Change parent' : 'Set parent'}
            </button>
          )}
          {canClearParent && (
            <BusyButton
              busy={busy === 'clear-parent'}
              busyLabel="Clearing…"
              disabled={busy !== null}
              onClick={() => void clearParent()}
            >
              Clear parent
            </BusyButton>
          )}
        </div>
      )}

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
    </section>
  );
}
