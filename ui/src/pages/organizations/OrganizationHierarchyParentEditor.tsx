import { useEffect, useRef, useState } from 'react';
import type {
  Organization,
  OrganizationParentSummary,
} from '../../api/client';
import { BusyButton, ErrorNotice, PermissionDenied } from '../../components/shared/Feedback';
import {
  OrganizationHierarchyParentForm,
  candidateUnavailableReason,
} from './OrganizationHierarchyParentForm';
import type { HierarchyActionResult } from './useOrganizationHierarchy';

export function OrganizationHierarchyParentEditor({
  organization,
  organizations,
  children,
  busy,
  onSetParent,
  onClearParent,
  onSelectOrganization,
}: {
  organization: Organization;
  organizations: Organization[];
  children: OrganizationParentSummary[];
  busy: 'set-parent' | 'clear-parent' | null;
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
      return;
    }
    if (result.changed) {
      restoreFocus.current = true;
      setEditing(false);
    }
    setActionError({
      title: failureTitle(result.changed),
      message: result.message,
    });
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
    <>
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
        <OrganizationHierarchyParentForm
          currentParentOrganizationId={
            organization.parentOrganizationId ?? null
          }
          candidates={candidates}
          directChildIds={directChildIds}
          parentDraft={parentDraft}
          draftIsValid={draftIsValid}
          busy={busy}
          selectRef={selectRef}
          onDraftChange={(value) => {
            setParentDraft(value);
            setActionError(null);
          }}
          onSubmit={() => void submitParent()}
          onCancel={cancelEditing}
        />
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
    </>
  );
}
