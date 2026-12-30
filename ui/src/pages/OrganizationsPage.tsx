import { useEffect, useState } from 'react';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
} from '../components/shared/Feedback';
import { PageHeader } from '../components/shared/PageHeader';
import { permissionRequiredText } from '../lib/permissions';
import {
  SessionPermissionsBoundary,
  useSessionPermissions,
} from '../lib/sessionPermissions';
import { AgentsCard } from '../components/organizations/AgentsCard';
import { CreateOrganizationCard } from '../components/organizations/CreateOrganizationCard';
import { MembersCard } from '../components/organizations/MembersCard';
import { OnboardingChecklistCard } from '../components/organizations/OnboardingChecklistCard';
import { OrganizationInvitationsCard } from '../components/organizations/OrganizationInvitationsCard';
import { OrganizationConfirmationDialog, type OrganizationConfirmation } from '../components/organizations/OrganizationConfirmationDialog';
import { OrganizationHierarchyCard } from '../components/organizations/OrganizationHierarchyCard';
import { OrganizationProfileCard } from '../components/organizations/OrganizationProfileCard';
import { OrganizationRelationshipsSection } from '../components/organizations/OrganizationRelationshipsCard';
import { OrganizationsCard } from '../components/organizations/OrganizationsCard';
import { OwnershipCard } from '../components/organizations/OwnershipCard';
import { PendingInvitationsCard } from '../components/organizations/PendingInvitationsCard';
import { ServiceIdentitiesCard } from '../components/organizations/ServiceIdentitiesCard';
import { useOrganizationHierarchy } from '../components/organizations/useOrganizationHierarchy';
import { useOrganizationsActions } from '../components/organizations/useOrganizationsActions';
import { useOrganizationsData } from '../components/organizations/useOrganizationsData';

export function OrganizationsPage() {
  return (
    <SessionPermissionsBoundary>
      <OrganizationsPageContent />
    </SessionPermissionsBoundary>
  );
}

function OrganizationsPageContent() {
  const { identity, permissions, can } = useSessionPermissions();
  const data = useOrganizationsData();
  const actions = useOrganizationsActions(data);
  const hierarchy = useOrganizationHierarchy(
    data.selected,
    data.refreshOrgData,
  );
  const {
    organizations,
    selectedId,
    selected,
    members,
    memberRoleDrafts,
    setMemberRoleDrafts,
    orgInvitations,
    myInvitations,
    loading,
    error,
    errorHelp,
    notice,
    busy,
    transferUserId,
    setTransferUserId,
    selectOrganization,
    switchOrganization,
    reloadOrganizations,
  } = data;
  const {
    createName,
    setCreateName,
    createDescription,
    setCreateDescription,
    profileName,
    setProfileName,
    profileDescription,
    setProfileDescription,
    inviteLoginName,
    setInviteLoginName,
    inviteRoles,
    setInviteRoles,
    userDisplayName,
    setUserDisplayName,
    userLoginName,
    setUserLoginName,
    userPassword,
    setUserPassword,
    userRole,
    setUserRole,
    previousOwnerRole,
    setPreviousOwnerRole,
    createOrganization,
    respondInvitation,
    updateProfile,
    changeLifecycle,
    leaveOrganization,
    saveMemberRoles,
    removeMember,
    createUser,
    inviteMember,
    revokeInvitation,
    transferOwnership,
  } = actions;
  const [confirmation, setConfirmation] =
    useState<OrganizationConfirmation | null>(null);
  const [checklistRefreshSignal, setChecklistRefreshSignal] = useState(0);

  useEffect(() => {
    setConfirmation(null);
  }, [selected?.organizationId]);

  const canCreateOrganization = can('organization.create', 'admin');
  const allow = (permission: string) =>
    selected?.permissions.includes(permission) ?? false;
  const currentUserId = identity?.userId ?? null;
  const canLeave =
    selected !== null &&
    currentUserId !== null &&
    selected.ownerUserId !== currentUserId;
  const selectedMember = members.find(
    (member) => member.userId === transferUserId,
  );
  const confirmBusy =
    confirmation?.type === 'lifecycle'
      ? busy === `lifecycle:${confirmation.action}`
      : confirmation?.type === 'transfer'
        ? busy === 'transfer-ownership'
        : confirmation?.type === 'leave'
          ? busy === 'lifecycle:leave'
          : false;

  const confirmPending = async () => {
    if (confirmation === null || selected === null) {
      setConfirmation(null);
      return;
    }
    if (confirmation.type === 'lifecycle') {
      await changeLifecycle(confirmation.action);
    } else if (confirmation.type === 'transfer') {
      await transferOwnership();
    } else {
      await leaveOrganization();
    }
    setConfirmation(null);
  };

  return (
    <section className="page">
      <PageHeader
        title="Organizations"
        description="Create organizations, switch the active organization, and manage membership."
      />

      {error !== null && (
        <ErrorNotice error={error}>
          {errorHelp && <p>{errorHelp}</p>}
          <div className="actions">
            <BusyButton
              busy={busy === 'reload-organizations'}
              busyLabel="Reloading…"
              onClick={() => void reloadOrganizations()}
            >
              Reload organizations
            </BusyButton>
          </div>
        </ErrorNotice>
      )}
      {notice && (
        <p className="notice" role="status">
          {notice}
        </p>
      )}

      {loading ? (
        <LoadingState label="Loading organizations…" />
      ) : (
        <>
          <PendingInvitationsCard
            invitations={myInvitations}
            busy={busy}
            onRespond={respondInvitation}
          />

          <OrganizationsCard
            organizations={organizations}
            selectedId={selectedId}
            busy={busy}
            onSwitch={switchOrganization}
            onSelect={selectOrganization}
          />

          {canCreateOrganization ? (
            <CreateOrganizationCard
              name={createName}
              description={createDescription}
              onNameChange={setCreateName}
              onDescriptionChange={setCreateDescription}
              onSubmit={createOrganization}
              busy={busy === 'create-organization'}
            />
          ) : (
            <PermissionDenied>
              <span>
                {permissionRequiredText(
                  'Creating an organization',
                  'organization.create',
                  permissions,
                ) ?? 'Creating an organization needs a human session.'}{' '}
                Accept an invitation from an organization owner or use a human
                administrator session to create one.
              </span>
            </PermissionDenied>
          )}

          {selected === null ? (
            <EmptyState>
              {organizations.length === 0
                ? 'No organization is selected. Accept a pending invitation or create an organization to manage its settings.'
                : 'Select an organization to manage its settings.'}
            </EmptyState>
          ) : (
            <>
              {selected.status === 'active' && (
                <OnboardingChecklistCard
                  key={selected.organizationId}
                  organization={selected}
                  members={members}
                  invitations={orgInvitations}
                  canReadMembers={allow('organization.members.read')}
                  canReadServiceIdentities={allow(
                    'organization.service_identities.read',
                  )}
                  canReadProjects={can('project.read', 'read')}
                  canUpdateProfile={allow('organization.update')}
                  canManageMembers={allow('organization.members.manage')}
                  refreshSignal={checklistRefreshSignal}
                />
              )}

              <OrganizationProfileCard
                organization={selected}
                busy={busy}
                canUpdate={allow('organization.update')}
                canRemove={allow('organization.remove')}
                profileName={profileName}
                profileDescription={profileDescription}
                onProfileNameChange={setProfileName}
                onProfileDescriptionChange={setProfileDescription}
                onUpdateProfile={updateProfile}
                onChangeLifecycle={(action) =>
                  setConfirmation({ type: 'lifecycle', action })
                }
                canLeave={canLeave}
                onRequestLeave={() => setConfirmation({ type: 'leave' })}
              />

              <OrganizationHierarchyCard
                organization={selected}
                organizations={organizations}
                children={hierarchy.children}
                childrenLoading={hierarchy.childrenLoading}
                childrenError={hierarchy.childrenError}
                busy={hierarchy.busy}
                onRetryChildren={() => void hierarchy.loadChildren()}
                onSetParent={hierarchy.setParent}
                onClearParent={hierarchy.clearParent}
                onSelectOrganization={selectOrganization}
              />

              {allow('organization.structure.read') && (
                <section
                  className="card"
                  aria-labelledby="organization-structure-link-heading"
                >
                  <h2 id="organization-structure-link-heading">Structure</h2>
                  <p className="muted">
                    Manage organizational units, hierarchy history and
                    separate-organization business relationships.
                  </p>
                  <a
                    className="button"
                    href={`/organizations/${encodeURIComponent(selected.organizationId)}/structure`}
                  >
                    Open structure
                  </a>
                </section>
              )}

              {(allow('workforce.read') ||
                allow('organization.structure.read')) && (
                <section
                  className="card"
                  aria-labelledby="organization-workforce-link-heading"
                >
                  <h2 id="organization-workforce-link-heading">
                    Workforce and governance
                  </h2>
                  <p className="muted">
                    Manage the human workforce, AI agents, positions and
                    organizational accountability for this organization.
                  </p>
                  <div className="actions">
                    {allow('workforce.read') && (
                      <>
                        <a
                          className="button"
                          href={`/organizations/${encodeURIComponent(selected.organizationId)}/workforce`}
                        >
                          Open workforce
                        </a>
                        <a
                          className="button"
                          href={`/organizations/${encodeURIComponent(selected.organizationId)}/workforce/agents`}
                        >
                          Open AI workforce
                        </a>
                        <a
                          className="button"
                          href={`/organizations/${encodeURIComponent(selected.organizationId)}/workforce/positions`}
                        >
                          Open positions
                        </a>
                      </>
                    )}
                    {allow('organization.structure.read') && (
                      <a
                        className="button"
                        href={`/organizations/${encodeURIComponent(selected.organizationId)}/governance`}
                      >
                        Open governance
                      </a>
                    )}
                  </div>
                </section>
              )}

              <OrganizationRelationshipsSection
                organizationId={selected.organizationId}
                organizations={organizations}
                canRead={allow('organization.structure.read')}
                canManage={allow('organization.structure.manage')}
              />

              <MembersCard
                organization={selected}
                members={members}
                memberRoleDrafts={memberRoleDrafts}
                onRolesChange={(userId, roles) =>
                  setMemberRoleDrafts((current) => ({
                    ...current,
                    [userId]: roles,
                  }))
                }
                busy={busy}
                canRead={allow('organization.members.read')}
                canManage={allow('organization.members.manage')}
                onSaveRoles={saveMemberRoles}
                onRemoveMember={removeMember}
                onCreateUser={createUser}
                userDisplayName={userDisplayName}
                userLoginName={userLoginName}
                userPassword={userPassword}
                userRole={userRole}
                onUserDisplayNameChange={setUserDisplayName}
                onUserLoginNameChange={setUserLoginName}
                onUserPasswordChange={setUserPassword}
                onUserRoleChange={setUserRole}
              />

              <OrganizationInvitationsCard
                invitations={orgInvitations}
                busy={busy}
                canManage={allow('organization.members.manage')}
                canRead={allow('organization.members.read')}
                inviteLoginName={inviteLoginName}
                inviteRoles={inviteRoles}
                onInviteLoginNameChange={setInviteLoginName}
                onInviteRolesChange={setInviteRoles}
                onInvite={inviteMember}
                onRevoke={revokeInvitation}
              />

              <ServiceIdentitiesCard
                organizationId={selected.organizationId}
                canRead={allow('organization.service_identities.read')}
                canManage={allow('organization.service_identities.manage')}
                onChanged={() =>
                  setChecklistRefreshSignal((value) => value + 1)
                }
              />

              <AgentsCard
                organization={selected}
                canRead={allow('organization.agents.read')}
                canManage={allow('organization.agents.manage')}
              />

              {allow('organization.ownership.transfer') && (
                <OwnershipCard
                  members={members}
                  transferUserId={transferUserId}
                  previousOwnerRole={previousOwnerRole}
                  onTransferUserIdChange={setTransferUserId}
                  onPreviousOwnerRoleChange={setPreviousOwnerRole}
                  onTransfer={() => setConfirmation({ type: 'transfer' })}
                  busy={busy}
                />
              )}
            </>
          )}
        </>
      )}

      {confirmation !== null && selected !== null && (
        <OrganizationConfirmationDialog
          confirmation={confirmation}
          organizationName={selected.name}
          selectedMemberName={selectedMember?.displayName}
          previousOwnerRole={previousOwnerRole}
          busy={confirmBusy}
          onConfirm={() => void confirmPending()}
          onCancel={() => {
            if (!confirmBusy) {
              setConfirmation(null);
            }
          }}
        />
      )}
    </section>
  );
}

export default OrganizationsPage;
