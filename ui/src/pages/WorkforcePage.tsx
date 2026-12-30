import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react';
import { useParams } from 'react-router-dom';
import {
  api,
  type MemberContact,
  type MemberEngagement,
  type WorkforceMember,
} from '../api/client';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  errorState,
  type ErrorState,
} from '../components/shared/Feedback';
import { PageHeader } from '../components/shared/PageHeader';
import {
  contactKindOptions,
  engagementTypeOptions,
  humanLabel,
  memberName,
  todayDate,
  useOrganizationForPage,
  WorkforceSectionNav,
} from '../components/workforce/shared';

export function WorkforcePage() {
  const { organizationId = '' } = useParams<{ organizationId: string }>();
  const {
    selected: organization,
    loading: organizationLoading,
    loadError: organizationError,
    has,
  } = useOrganizationForPage(organizationId);
  const canRead = has('workforce.read');
  const canManage = has('workforce.manage');
  const alive = useRef(true);

  const [members, setMembers] = useState<WorkforceMember[]>([]);
  const [membersLoading, setMembersLoading] = useState(false);
  const [membersError, setMembersError] = useState<ErrorState | null>(null);
  const [includeEnded, setIncludeEnded] = useState(false);
  const [selectedMemberId, setSelectedMemberId] = useState<string | null>(null);
  const [mutationError, setMutationError] = useState<ErrorState | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const [givenName, setGivenName] = useState('');
  const [familyName, setFamilyName] = useState('');
  const [displayName, setDisplayName] = useState('');
  const [primaryEngagementType, setPrimaryEngagementType] = useState('employee');
  const [employmentStartDate, setEmploymentStartDate] = useState('');
  const [employmentEndDate, setEmploymentEndDate] = useState('');

  const [engagements, setEngagements] = useState<MemberEngagement[]>([]);
  const [contacts, setContacts] = useState<MemberContact[]>([]);
  const [profileLoading, setProfileLoading] = useState(false);
  const [profileError, setProfileError] = useState<ErrorState | null>(null);
  const [linkedUserId, setLinkedUserId] = useState('');
  const [engagementType, setEngagementType] = useState('employee');
  const [engagementStartDate, setEngagementStartDate] = useState('');
  const [engagementJobTitle, setEngagementJobTitle] = useState('');
  const [contactKind, setContactKind] = useState('work_email');
  const [contactValue, setContactValue] = useState('');
  const [contactPrimary, setContactPrimary] = useState(false);
  const [endMemberDate, setEndMemberDate] = useState(todayDate());
  const [endMemberReason, setEndMemberReason] = useState('');

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  useEffect(() => {
    setMembers([]);
    setSelectedMemberId(null);
    setEngagements([]);
    setContacts([]);
    setMutationError(null);
    setNotice(null);
    setProfileError(null);
  }, [organizationId]);

  const loadMembers = useCallback(async () => {
    if (!canRead) {
      setMembers([]);
      setMembersError(null);
      return;
    }
    setMembersLoading(true);
    setMembersError(null);
    try {
      const result = await api.workforceMembers(organizationId, includeEnded);
      if (alive.current) {
        setMembers(result.members);
      }
    } catch (cause) {
      if (alive.current) {
        setMembersError(errorState(cause));
      }
    } finally {
      if (alive.current) {
        setMembersLoading(false);
      }
    }
  }, [canRead, includeEnded, organizationId]);

  useEffect(() => {
    void loadMembers();
  }, [loadMembers]);

  const selectedMember =
    members.find((member) => member.memberId === selectedMemberId) ?? null;

  const loadProfile = useCallback(
    async (memberId: string) => {
      if (!organizationId) {
        return;
      }
      setProfileLoading(true);
      setProfileError(null);
      try {
        const [engagementResult, contactResult] = await Promise.all([
          api.memberEngagements(organizationId, memberId),
          api.memberContacts(organizationId, memberId),
        ]);
        if (alive.current) {
          setEngagements(engagementResult.engagements);
          setContacts(contactResult.contacts);
        }
      } catch (cause) {
        if (alive.current) {
          setProfileError(errorState(cause));
        }
      } finally {
        if (alive.current) {
          setProfileLoading(false);
        }
      }
    },
    [organizationId],
  );

  useEffect(() => {
    if (selectedMemberId) {
      setEndMemberDate(todayDate());
      setEndMemberReason('');
      setLinkedUserId('');
      void loadProfile(selectedMemberId);
    } else {
      setEngagements([]);
      setContacts([]);
    }
  }, [loadProfile, selectedMemberId]);

  const replaceMember = (updated: WorkforceMember) => {
    setMembers((current) =>
      current.map((item) =>
        item.memberId === updated.memberId ? updated : item,
      ),
    );
  };

  const runAction = async (
    action: () => Promise<void>,
    successNotice: string,
  ) => {
    setBusy(true);
    setMutationError(null);
    setNotice(null);
    try {
      await action();
      if (alive.current) {
        setNotice(successNotice);
      }
    } catch (cause) {
      if (alive.current) {
        setMutationError(errorState(cause));
      }
    } finally {
      if (alive.current) {
        setBusy(false);
      }
    }
  };

  const createMember = async (event: FormEvent) => {
    event.preventDefault();
    await runAction(async () => {
      const created = await api.createWorkforceMember(organizationId, {
        givenName: givenName.trim(),
        familyName: familyName.trim() || null,
        displayName: displayName.trim() || null,
        primaryEngagementType,
        employmentStartDate: employmentStartDate || null,
        employmentEndDate: employmentEndDate || null,
      });
      setGivenName('');
      setFamilyName('');
      setDisplayName('');
      setEmploymentStartDate('');
      setEmploymentEndDate('');
      await loadMembers();
      if (alive.current) {
        setSelectedMemberId(created.memberId);
      }
    }, 'Member created.');
  };

  const linkUser = async (event: FormEvent) => {
    event.preventDefault();
    if (!selectedMember) {
      return;
    }
    await runAction(async () => {
      const updated = await api.linkWorkforceMemberUser(
        organizationId,
        selectedMember.memberId,
        {
          userId: linkedUserId.trim(),
          expectedRowVersion: selectedMember.rowVersion,
        },
      );
      replaceMember(updated);
      setLinkedUserId('');
    }, 'Login linked to member.');
  };

  const endMember = async (event: FormEvent) => {
    event.preventDefault();
    if (!selectedMember) {
      return;
    }
    await runAction(async () => {
      const updated = await api.endWorkforceMember(
        organizationId,
        selectedMember.memberId,
        {
          endDate: endMemberDate,
          reason: endMemberReason.trim() || null,
          expectedRowVersion: selectedMember.rowVersion,
        },
      );
      replaceMember(updated);
    }, 'Membership ended.');
  };

  const createEngagement = async (event: FormEvent) => {
    event.preventDefault();
    if (!selectedMember) {
      return;
    }
    await runAction(async () => {
      await api.createMemberEngagement(organizationId, selectedMember.memberId, {
        engagementType,
        startDate: engagementStartDate,
        jobTitleText: engagementJobTitle.trim() || null,
      });
      setEngagementStartDate('');
      setEngagementJobTitle('');
      await loadProfile(selectedMember.memberId);
    }, 'Engagement added.');
  };

  const endEngagement = async (engagement: MemberEngagement) => {
    if (!selectedMember) {
      return;
    }
    await runAction(async () => {
      await api.endMemberEngagement(
        organizationId,
        selectedMember.memberId,
        engagement.engagementId,
        {
          endDate: todayDate(),
          reasonForEnding: 'Ended from member profile',
          expectedRowVersion: engagement.rowVersion,
        },
      );
      await loadProfile(selectedMember.memberId);
    }, 'Engagement ended.');
  };

  const createContact = async (event: FormEvent) => {
    event.preventDefault();
    if (!selectedMember) {
      return;
    }
    await runAction(async () => {
      await api.createMemberContact(organizationId, selectedMember.memberId, {
        kind: contactKind,
        value: contactValue.trim(),
        isPrimary: contactPrimary,
      });
      setContactValue('');
      setContactPrimary(false);
      await loadProfile(selectedMember.memberId);
    }, 'Contact point added.');
  };

  return (
    <section className="page">
      <PageHeader
        title="Workforce"
        description={
          organization
            ? `Human workforce directory for ${organization.name}.`
            : 'Human workforce directory.'
        }
        back={{ to: '/organizations', label: 'Back to organizations' }}
      />

      {organizationLoading && <LoadingState label="Loading workforce…" />}
      {!organizationLoading && organizationError && (
        <ErrorNotice error={organizationError} />
      )}
      {!organizationLoading && !organizationError && organization && !canRead && (
        <PermissionDenied>
          Viewing the workforce directory needs workforce.read in this
          organization.
        </PermissionDenied>
      )}

      {!organizationLoading && !organizationError && organization && canRead && (
        <>
          <WorkforceSectionNav
            organizationId={organizationId}
            current="workforce"
          />

          {notice && (
            <p className="notice" role="status">
              {notice}
            </p>
          )}
          {mutationError && (
            <ErrorNotice error={mutationError} title="Could not save changes" />
          )}

          <section className="card" aria-labelledby="workforce-members-heading">
            <div className="organization-row">
              <div>
                <h2 id="workforce-members-heading">Members</h2>
                <p className="muted">
                  People engaged by this organization. Workforce records do not
                  grant StoryForge permissions.
                </p>
              </div>
              <div className="actions">
                <label className="checkbox-field small">
                  <input
                    type="checkbox"
                    checked={includeEnded}
                    onChange={(event) =>
                      setIncludeEnded(event.target.checked)
                    }
                  />
                  <span>Show ended members</span>
                </label>
              </div>
            </div>

            {canManage && (
              <form
                className="form-grid"
                aria-label="Add member"
                onSubmit={(event) => void createMember(event)}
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
                    onChange={(event) =>
                      setEmploymentEndDate(event.target.value)
                    }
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
                onRetry={() => void loadMembers()}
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
                              aria-pressed={
                                member.memberId === selectedMemberId
                              }
                              onClick={() =>
                                setSelectedMemberId(member.memberId)
                              }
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

          {selectedMember && (
            <section
              className="card"
              aria-labelledby="member-profile-heading"
            >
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
                <button
                  type="button"
                  onClick={() => setSelectedMemberId(null)}
                >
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
                  onSubmit={(event) => void linkUser(event)}
                >
                  <label className="field">
                    <span>User ID</span>
                    <input
                      required
                      value={linkedUserId}
                      onChange={(event) =>
                        setLinkedUserId(event.target.value)
                      }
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
                  onSubmit={(event) => void endMember(event)}
                >
                  <label className="field">
                    <span>Membership end date</span>
                    <input
                      required
                      type="date"
                      value={endMemberDate}
                      onChange={(event) =>
                        setEndMemberDate(event.target.value)
                      }
                    />
                  </label>
                  <label className="field">
                    <span>End reason</span>
                    <input
                      value={endMemberReason}
                      onChange={(event) =>
                        setEndMemberReason(event.target.value)
                      }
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
                        <strong>
                          {humanLabel(engagement.engagementType)}
                        </strong>{' '}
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
                            onClick={() => void endEngagement(engagement)}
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
                    onSubmit={(event) => void createEngagement(event)}
                  >
                    <label className="field">
                      <span>Engagement type</span>
                      <select
                        value={engagementType}
                        onChange={(event) =>
                          setEngagementType(event.target.value)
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
                      <li
                        key={contact.contactPointId}
                        className="list-item"
                      >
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
                    onSubmit={(event) => void createContact(event)}
                  >
                    <label className="field">
                      <span>Contact kind</span>
                      <select
                        value={contactKind}
                        onChange={(event) =>
                          setContactKind(event.target.value)
                        }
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
                        onChange={(event) =>
                          setContactValue(event.target.value)
                        }
                      />
                    </label>
                    <label className="checkbox-field">
                      <input
                        type="checkbox"
                        checked={contactPrimary}
                        onChange={(event) =>
                          setContactPrimary(event.target.checked)
                        }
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
          )}
        </>
      )}
    </section>
  );
}

export default WorkforcePage;
