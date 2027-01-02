import type { FormEvent } from 'react';
import type {
  MemberContact,
  MemberEngagement,
  WorkforceMember,
} from '../api/client';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
  type ErrorState,
} from '../components/shared/Feedback';
import {
  contactKindOptions,
  engagementTypeOptions,
  humanLabel,
  memberName,
} from '../components/workforce/shared';

interface WorkforceMemberProfileProps {
  selectedMember: WorkforceMember;
  onClose: () => void;
  canManage: boolean;
  busy: boolean;
  profileError: ErrorState | null;
  profileLoading: boolean;
  linkedUserId: string;
  setLinkedUserId: (value: string) => void;
  linkUser: (event: FormEvent) => void;
  endMemberDate: string;
  setEndMemberDate: (value: string) => void;
  endMemberReason: string;
  setEndMemberReason: (value: string) => void;
  endMember: (event: FormEvent) => void;
  engagements: MemberEngagement[];
  endEngagement: (engagement: MemberEngagement) => void;
  engagementType: string;
  setEngagementType: (value: string) => void;
  engagementStartDate: string;
  setEngagementStartDate: (value: string) => void;
  engagementJobTitle: string;
  setEngagementJobTitle: (value: string) => void;
  createEngagement: (event: FormEvent) => void;
  contacts: MemberContact[];
  contactKind: string;
  setContactKind: (value: string) => void;
  contactValue: string;
  setContactValue: (value: string) => void;
  contactPrimary: boolean;
  setContactPrimary: (value: boolean) => void;
  createContact: (event: FormEvent) => void;
}

export function WorkforceMemberProfile({
  selectedMember,
  onClose,
  canManage,
  busy,
  profileError,
  profileLoading,
  linkedUserId,
  setLinkedUserId,
  linkUser,
  endMemberDate,
  setEndMemberDate,
  endMemberReason,
  setEndMemberReason,
  endMember,
  engagements,
  endEngagement,
  engagementType,
  setEngagementType,
  engagementStartDate,
  setEngagementStartDate,
  engagementJobTitle,
  setEngagementJobTitle,
  createEngagement,
  contacts,
  contactKind,
  setContactKind,
  contactValue,
  setContactValue,
  contactPrimary,
  setContactPrimary,
  createContact,
}: WorkforceMemberProfileProps) {
  return (
    <section className="card" aria-labelledby="member-profile-heading">
      <div className="organization-row">
        <div>
          <h2 id="member-profile-heading">
            Member profile: {memberName(selectedMember)}
          </h2>
          <p className="muted">
            Workforce identity and login link for{' '}
            {memberName(selectedMember)}.
          </p>
        </div>
        <button type="button" onClick={onClose}>
          Close profile
        </button>
      </div>

      <dl className="detail-list">
        <div>
          <dt>Status</dt>
          <dd>{humanLabel(selectedMember.status)}</dd>
        </div>
        <div>
          <dt>Primary engagement</dt>
          <dd>
            {selectedMember.primaryEngagementType
              ? humanLabel(selectedMember.primaryEngagementType)
              : '—'}
          </dd>
        </div>
        <div>
          <dt>Employment dates</dt>
          <dd>
            {selectedMember.employmentStartDate ?? 'Open start'} to{' '}
            {selectedMember.employmentEndDate ?? 'open-ended'}
          </dd>
        </div>
        <div>
          <dt>Login link</dt>
          <dd>
            {selectedMember.userId ? (
              <code>{selectedMember.userId}</code>
            ) : (
              'Not linked'
            )}
          </dd>
        </div>
      </dl>

      {profileError && <ErrorNotice error={profileError} />}
      {profileLoading && <LoadingState label="Loading profile…" />}

      {canManage && selectedMember.status !== 'ended' && (
        <form
          className="form-grid"
          aria-label="Link login to member"
          onSubmit={(event) => linkUser(event)}
        >
          <label className="field">
            <span>User ID</span>
            <input
              required
              value={linkedUserId}
              onChange={(event) => setLinkedUserId(event.target.value)}
              placeholder="user id"
            />
          </label>
          <div className="actions">
            <BusyButton busy={busy} type="submit">
              Link login
            </BusyButton>
          </div>
        </form>
      )}

      {canManage && selectedMember.status !== 'ended' && (
        <form
          className="form-grid"
          aria-label="End membership"
          onSubmit={(event) => endMember(event)}
        >
          <label className="field">
            <span>Membership end date</span>
            <input
              required
              type="date"
              value={endMemberDate}
              onChange={(event) => setEndMemberDate(event.target.value)}
            />
          </label>
          <label className="field">
            <span>End reason</span>
            <input
              value={endMemberReason}
              onChange={(event) => setEndMemberReason(event.target.value)}
            />
          </label>
          <div className="actions">
            <BusyButton busy={busy} type="submit">
              End membership
            </BusyButton>
          </div>
        </form>
      )}

      <section aria-labelledby="member-engagements-heading">
        <h3 id="member-engagements-heading">Engagements</h3>
        {engagements.length === 0 ? (
          <EmptyState>No engagements are recorded.</EmptyState>
        ) : (
          <ul className="list" aria-label="Member engagements">
            {engagements.map((engagement) => (
              <li key={engagement.engagementId} className="list-item">
                <strong>{humanLabel(engagement.engagementType)}</strong>{' '}
                <span className="badge">
                  {humanLabel(engagement.status)}
                </span>
                <p className="muted small">
                  {engagement.startDate} to{' '}
                  {engagement.endDate ?? 'open-ended'}
                  {engagement.jobTitleText
                    ? ` · ${engagement.jobTitleText}`
                    : ''}
                </p>
                {canManage && engagement.status !== 'ended' && (
                  <button
                    type="button"
                    disabled={busy}
                    aria-label={`End ${engagement.engagementType} engagement`}
                    onClick={() => endEngagement(engagement)}
                  >
                    End engagement
                  </button>
                )}
              </li>
            ))}
          </ul>
        )}
        {canManage && selectedMember.status !== 'ended' && (
          <form
            className="form-grid"
            aria-label="Add engagement"
            onSubmit={(event) => createEngagement(event)}
          >
            <label className="field">
              <span>Engagement type</span>
              <select
                value={engagementType}
                onChange={(event) => setEngagementType(event.target.value)}
              >
                {engagementTypeOptions.map((option) => (
                  <option key={option} value={option}>
                    {humanLabel(option)}
                  </option>
                ))}
              </select>
            </label>
            <label className="field">
              <span>Engagement start date</span>
              <input
                required
                type="date"
                value={engagementStartDate}
                onChange={(event) =>
                  setEngagementStartDate(event.target.value)
                }
              />
            </label>
            <label className="field">
              <span>Job title</span>
              <input
                value={engagementJobTitle}
                onChange={(event) =>
                  setEngagementJobTitle(event.target.value)
                }
              />
            </label>
            <div className="actions">
              <BusyButton busy={busy} type="submit">
                Add engagement
              </BusyButton>
            </div>
          </form>
        )}
      </section>

      <section aria-labelledby="member-contacts-heading">
        <h3 id="member-contacts-heading">Contacts</h3>
        {contacts.length === 0 ? (
          <EmptyState>No contact points are recorded.</EmptyState>
        ) : (
          <ul className="list" aria-label="Member contacts">
            {contacts.map((contact) => (
              <li key={contact.contactPointId} className="list-item">
                <strong>{humanLabel(contact.kind)}</strong>
                {contact.isPrimary && (
                  <>
                    {' '}
                    <span className="badge">Primary</span>
                  </>
                )}
                <p className="muted small">{contact.value}</p>
              </li>
            ))}
          </ul>
        )}
        {canManage && (
          <form
            className="form-grid"
            aria-label="Add contact point"
            onSubmit={(event) => createContact(event)}
          >
            <label className="field">
              <span>Contact kind</span>
              <select
                value={contactKind}
                onChange={(event) => setContactKind(event.target.value)}
              >
                {contactKindOptions.map((option) => (
                  <option key={option} value={option}>
                    {humanLabel(option)}
                  </option>
                ))}
              </select>
            </label>
            <label className="field">
              <span>Contact value</span>
              <input
                required
                value={contactValue}
                onChange={(event) => setContactValue(event.target.value)}
              />
            </label>
            <label className="checkbox-field">
              <input
                type="checkbox"
                checked={contactPrimary}
                onChange={(event) => setContactPrimary(event.target.checked)}
              />
              <span>Primary contact</span>
            </label>
            <div className="actions">
              <BusyButton busy={busy} type="submit">
                Add contact
              </BusyButton>
            </div>
          </form>
        )}
      </section>
    </section>
  );
}
