import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react';
import { useParams } from 'react-router-dom';
import {
  api,
  type MemberContact,
  type MemberEngagement,
  type WorkforceMember,
} from '../api/client';
import {
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  errorState,
  type ErrorState,
} from '../components/shared/Feedback';
import { PageHeader } from '../components/shared/PageHeader';
import {
  todayDate,
  useOrganizationForPage,
  WorkforceSectionNav,
} from '../components/workforce/shared';
import { WorkforceMemberDirectory } from './WorkforceMemberDirectory';
import { WorkforceMemberProfile } from './WorkforceMemberProfile';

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

          <WorkforceMemberDirectory
            canManage={canManage}
            busy={busy}
            includeEnded={includeEnded}
            setIncludeEnded={setIncludeEnded}
            givenName={givenName}
            setGivenName={setGivenName}
            familyName={familyName}
            setFamilyName={setFamilyName}
            displayName={displayName}
            setDisplayName={setDisplayName}
            primaryEngagementType={primaryEngagementType}
            setPrimaryEngagementType={setPrimaryEngagementType}
            employmentStartDate={employmentStartDate}
            setEmploymentStartDate={setEmploymentStartDate}
            employmentEndDate={employmentEndDate}
            setEmploymentEndDate={setEmploymentEndDate}
            createMember={(event) => void createMember(event)}
            membersError={membersError}
            loadMembers={() => void loadMembers()}
            membersLoading={membersLoading}
            members={members}
            selectedMemberId={selectedMemberId}
            setSelectedMemberId={setSelectedMemberId}
          />

          {selectedMember && (
            <WorkforceMemberProfile
              selectedMember={selectedMember}
              onClose={() => setSelectedMemberId(null)}
              canManage={canManage}
              busy={busy}
              profileError={profileError}
              profileLoading={profileLoading}
              linkedUserId={linkedUserId}
              setLinkedUserId={setLinkedUserId}
              linkUser={(event) => void linkUser(event)}
              endMemberDate={endMemberDate}
              setEndMemberDate={setEndMemberDate}
              endMemberReason={endMemberReason}
              setEndMemberReason={setEndMemberReason}
              endMember={(event) => void endMember(event)}
              engagements={engagements}
              endEngagement={(engagement) => void endEngagement(engagement)}
              engagementType={engagementType}
              setEngagementType={setEngagementType}
              engagementStartDate={engagementStartDate}
              setEngagementStartDate={setEngagementStartDate}
              engagementJobTitle={engagementJobTitle}
              setEngagementJobTitle={setEngagementJobTitle}
              createEngagement={(event) => void createEngagement(event)}
              contacts={contacts}
              contactKind={contactKind}
              setContactKind={setContactKind}
              contactValue={contactValue}
              setContactValue={setContactValue}
              contactPrimary={contactPrimary}
              setContactPrimary={setContactPrimary}
              createContact={(event) => void createContact(event)}
            />
          )}
        </>
      )}
    </section>
  );
}

export default WorkforcePage;
