import type { RefObject } from 'react';
import type { Organization } from '../../api/client';
import { BusyButton } from '../../components/shared/Feedback';

export function candidateUnavailableReason(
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

export function OrganizationHierarchyParentForm({
  currentParentOrganizationId,
  candidates,
  directChildIds,
  parentDraft,
  draftIsValid,
  busy,
  selectRef,
  onDraftChange,
  onSubmit,
  onCancel,
}: {
  currentParentOrganizationId: string | null;
  candidates: Organization[];
  directChildIds: Set<string>;
  parentDraft: string;
  draftIsValid: boolean;
  busy: 'set-parent' | 'clear-parent' | null;
  selectRef: RefObject<HTMLSelectElement | null>;
  onDraftChange: (value: string) => void;
  onSubmit: () => void;
  onCancel: () => void;
}) {
  return (
    <form
      className="organization-parent-form"
      onSubmit={(event) => {
        event.preventDefault();
        onSubmit();
      }}
      onKeyDown={(event) => {
        if (event.key === 'Escape' && busy === null) {
          event.preventDefault();
          onCancel();
        }
      }}
    >
      <label className="field">
        <span>Parent organization</span>
        <select
          ref={selectRef}
          value={parentDraft}
          disabled={busy !== null}
          onChange={(event) => onDraftChange(event.target.value)}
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
              candidate.organizationId === currentParentOrganizationId;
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
        Both this organization and the parent organization must be active, and
        you need organization.update on both. The path can contain at most 8
        organizations.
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
        <BusyButton onClick={onCancel} disabled={busy !== null}>
          Cancel
        </BusyButton>
      </div>
    </form>
  );
}
