import {
  ErrorNotice,
  LoadingState,
  PermissionDenied,
} from '../components/shared/Feedback';
import { ConfirmDialog } from '../components/shared/ConfirmDialog';
import { PageHeader } from '../components/shared/PageHeader';
import { WorkforceSectionNav } from '../components/workforce/shared';
import { OrganizationGovernanceAssignmentsSection } from './OrganizationGovernanceAssignmentsSection';
import { OrganizationGovernanceAuthoritiesSection } from './OrganizationGovernanceAuthoritiesSection';
import { OrganizationGovernanceResponsibilitiesSection } from './OrganizationGovernanceResponsibilitiesSection';
import { OrganizationGovernanceRoleDetail } from './OrganizationGovernanceRoleDetail';
import { OrganizationGovernanceRolesSection } from './OrganizationGovernanceRolesSection';
import { useOrganizationGovernance } from './useOrganizationGovernance';

export function OrganizationGovernancePage() {
  const g = useOrganizationGovernance();
  const {
    organizationId,
    organization,
    organizationLoading,
    organizationError,
    canRead,
    notice,
    mutationError,
    loadError,
    loadAll,
    loading,
    roleAssignments,
    selectedRole,
    archiveTarget,
    setArchiveTarget,
    busy,
    confirmArchive,
  } = g;

  return (
    <section className="page">
      <PageHeader
        title="Governance"
        description={
          organization
            ? `Organizational roles, responsibilities, authorities and assignments for ${organization.name}.`
            : 'Organizational roles, responsibilities, authorities and assignments.'
        }
        back={{ to: '/organizations', label: 'Back to organizations' }}
      />

      {organizationLoading && <LoadingState label="Loading governance…" />}
      {!organizationLoading && organizationError && (
        <ErrorNotice error={organizationError} />
      )}
      {!organizationLoading && !organizationError && organization && !canRead && (
        <PermissionDenied>
          Viewing governance needs organization.structure.read in this
          organization.
        </PermissionDenied>
      )}

      {!organizationLoading && !organizationError && organization && canRead && (
        <>
          <WorkforceSectionNav
            organizationId={organizationId}
            current="governance"
          />

          <p className="notice" role="note">
            Organizational roles describe accountability and do not grant
            CronusFlow permissions. CronusFlow application access stays in the
            organization member role settings.
          </p>

          {notice && (
            <p className="notice" role="status">
              {notice}
            </p>
          )}
          {mutationError && (
            <ErrorNotice error={mutationError} title="Could not save changes" />
          )}
          {loadError && (
            <ErrorNotice
              error={loadError}
              onRetry={() => void loadAll()}
              retryLabel="Reload governance"
            />
          )}

          {loading ? (
            <LoadingState label="Loading governance…" />
          ) : (
            <>
              <OrganizationGovernanceRolesSection g={g} />
              {selectedRole && <OrganizationGovernanceRoleDetail g={g} />}
              <OrganizationGovernanceResponsibilitiesSection g={g} />
              <OrganizationGovernanceAuthoritiesSection g={g} />
              {roleAssignments.length > 0 && (
                <OrganizationGovernanceAssignmentsSection g={g} />
              )}
            </>
          )}

          {archiveTarget && (
            <ConfirmDialog
              open
              title={
                archiveTarget.kind === 'role'
                  ? `Archive ${archiveTarget.role.name}?`
                  : archiveTarget.kind === 'responsibility'
                    ? `Archive ${archiveTarget.responsibility.title}?`
                    : `Archive ${archiveTarget.authority.title}?`
              }
              confirmLabel={
                archiveTarget.kind === 'role'
                  ? 'Archive role'
                  : archiveTarget.kind === 'responsibility'
                    ? 'Archive responsibility'
                    : 'Archive authority'
              }
              danger
              busy={busy}
              onCancel={() => {
                if (!busy) {
                  setArchiveTarget(null);
                }
              }}
              onConfirm={() => void confirmArchive()}
            >
              <p>
                Archiving removes this governance definition from active use.
                Existing assignments and history stay available.
              </p>
            </ConfirmDialog>
          )}
        </>
      )}
    </section>
  );
}

export default OrganizationGovernancePage;
