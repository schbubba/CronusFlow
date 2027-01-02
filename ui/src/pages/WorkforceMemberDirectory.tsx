import type { FormEvent } from 'react';
import type { WorkforceMember } from '../api/client';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
  type ErrorState,
} from '../components/shared/Feedback';
import {
  engagementTypeOptions,
  humanLabel,
  memberName,
} from '../components/workforce/shared';

interface WorkforceMemberDirectoryProps {
  canManage: boolean;
  busy: boolean;
  includeEnded: boolean;
  setIncludeEnded: (value: boolean) => void;
  givenName: string;
  setGivenName: (value: string) => void;
  familyName: string;
  setFamilyName: (value: string) => void;
  displayName: string;
  setDisplayName: (value: string) => void;
  primaryEngagementType: string;
  setPrimaryEngagementType: (value: string) => void;
  employmentStartDate: string;
  setEmploymentStartDate: (value: string) => void;
  employmentEndDate: string;
  setEmploymentEndDate: (value: string) => void;
  createMember: (event: FormEvent) => void;
  membersError: ErrorState | null;
  loadMembers: () => void;
  membersLoading: boolean;
  members: WorkforceMember[];
  selectedMemberId: string | null;
  setSelectedMemberId: (value: string | null) => void;
}

export function WorkforceMemberDirectory({
  canManage,
  busy,
  includeEnded,
  setIncludeEnded,
  givenName,
  setGivenName,
  familyName,
  setFamilyName,
  displayName,
  setDisplayName,
  primaryEngagementType,
  setPrimaryEngagementType,
  employmentStartDate,
  setEmploymentStartDate,
  employmentEndDate,
  setEmploymentEndDate,
  createMember,
  membersError,
  loadMembers,
  membersLoading,
  members,
  selectedMemberId,
  setSelectedMemberId,
}: WorkforceMemberDirectoryProps) {
  return (
    <section className="card" aria-labelledby="workforce-members-heading">
      <div className="organization-row">
        <div>
          <h2 id="workforce-members-heading">Members</h2>
          <p className="muted">
            People engaged by this organization. Workforce records do not grant
            CronusFlow permissions.
          </p>
        </div>
        <div className="actions">
          <label className="checkbox-field small">
            <input
              type="checkbox"
              checked={includeEnded}
              onChange={(event) => setIncludeEnded(event.target.checked)}
            />
            <span>Show ended members</span>
          </label>
        </div>
      </div>

      {canManage && (
        <form
          className="form-grid"
          aria-label="Add member"
          onSubmit={(event) => createMember(event)}
        >
          <label className="field">
            <span>Given name</span>
            <input
              required
              value={givenName}
              onChange={(event) => setGivenName(event.target.value)}
            />
          </label>
          <label className="field">
            <span>Family name</span>
            <input
              value={familyName}
              onChange={(event) => setFamilyName(event.target.value)}
            />
          </label>
          <label className="field">
            <span>Display name</span>
            <input
              value={displayName}
              onChange={(event) => setDisplayName(event.target.value)}
            />
          </label>
          <label className="field">
            <span>Primary engagement type</span>
            <select
              value={primaryEngagementType}
              onChange={(event) =>
                setPrimaryEngagementType(event.target.value)
              }
            >
              {engagementTypeOptions.map((option) => (
                <option key={option} value={option}>
                  {humanLabel(option)}
                </option>
              ))}
            </select>
          </label>
          <label className="field">
            <span>Employment start date</span>
            <input
              type="date"
              value={employmentStartDate}
              onChange={(event) =>
                setEmploymentStartDate(event.target.value)
              }
            />
          </label>
          <label className="field">
            <span>Employment end date</span>
            <input
              type="date"
              value={employmentEndDate}
              onChange={(event) => setEmploymentEndDate(event.target.value)}
            />
          </label>
          <div className="actions">
            <BusyButton busy={busy} type="submit">
              Add member
            </BusyButton>
          </div>
        </form>
      )}

      {membersError && (
        <ErrorNotice
          error={membersError}
          onRetry={() => loadMembers()}
          retryLabel="Reload members"
        />
      )}
      {membersLoading ? (
        <LoadingState label="Loading members…" />
      ) : members.length === 0 ? (
        <EmptyState>
          {canManage
            ? 'No workforce members yet. Add the first member to begin.'
            : 'No workforce members are recorded for this organization.'}
        </EmptyState>
      ) : (
        <div className="table-wrap">
          <table className="table">
            <thead>
              <tr>
                <th scope="col">Name</th>
                <th scope="col">Status</th>
                <th scope="col">Engagement</th>
                <th scope="col">Login link</th>
                <th scope="col">Actions</th>
              </tr>
            </thead>
            <tbody>
              {members.map((member) => {
                const name = memberName(member);
                return (
                  <tr key={member.memberId}>
                    <th scope="row">{name}</th>
                    <td>
                      <span className="badge">
                        {humanLabel(member.status)}
                      </span>
                    </td>
                    <td>
                      {member.primaryEngagementType
                        ? humanLabel(member.primaryEngagementType)
                        : '—'}
                    </td>
                    <td>
                      {member.userId ? (
                        <code>{member.userId}</code>
                      ) : (
                        'Not linked'
                      )}
                    </td>
                    <td>
                      <button
                        type="button"
                        aria-label={`View profile for ${name}`}
                        aria-pressed={member.memberId === selectedMemberId}
                        onClick={() => setSelectedMemberId(member.memberId)}
                      >
                        Profile
                      </button>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}
