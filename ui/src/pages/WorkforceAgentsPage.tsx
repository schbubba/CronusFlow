import { useParams } from 'react-router-dom';
import {
  ErrorNotice,
  LoadingState,
  PermissionDenied,
} from '../components/shared/Feedback';
import { ConfirmDialog } from '../components/shared/ConfirmDialog';
import { PageHeader } from '../components/shared/PageHeader';
import { WorkforceSectionNav } from '../components/workforce/shared';
import { WorkforceAgentDefinitionsSection } from './WorkforceAgentDefinitionsSection';
import { WorkforceAgentDetailSection } from './WorkforceAgentDetailSection';
import { WorkforceAgentsListSection } from './WorkforceAgentsListSection';
import { useWorkforceAgentsController } from './workforceAgentsController';

export function WorkforceAgentsPage() {
  const { organizationId = '' } = useParams<{ organizationId: string }>();
  const controller = useWorkforceAgentsController(organizationId);
  const {
    organization,
    organizationLoading,
    organizationError,
    canRead,
    notice,
    mutationError,
    loadError,
    loadAll,
    loading,
    confirmation,
    setConfirmation,
    busy,
    transitionAgent,
    replaceAgentWithSuccessor,
  } = controller;

  return (
    <section className="page">
      <PageHeader
        title="AI workforce"
        description={
          organization
            ? `Agent definitions, workforce agents and service bindings for ${organization.name}.`
            : 'Agent definitions, workforce agents and service bindings.'
        }
        back={{ to: '/organizations', label: 'Back to organizations' }}
      />

      {organizationLoading && <LoadingState label="Loading AI workforce…" />}
      {!organizationLoading && organizationError && (
        <ErrorNotice error={organizationError} />
      )}
      {!organizationLoading &&
        !organizationError &&
        organization &&
        !canRead && (
          <PermissionDenied>
            Viewing the AI workforce needs workforce.read in this organization.
          </PermissionDenied>
        )}

      {!organizationLoading &&
        !organizationError &&
        organization &&
        canRead && (
          <>
            <WorkforceSectionNav
              organizationId={organizationId}
              current="agents"
            />

            {notice && (
              <p className="notice" role="status">
                {notice}
              </p>
            )}
            {mutationError && (
              <ErrorNotice
                error={mutationError}
                title="Could not save changes"
              />
            )}
            {loadError && (
              <ErrorNotice
                error={loadError}
                onRetry={() => void loadAll()}
                retryLabel="Reload AI workforce"
              />
            )}

            {loading ? (
              <LoadingState label="Loading AI workforce…" />
            ) : (
              <>
                <WorkforceAgentDefinitionsSection controller={controller} />
                <WorkforceAgentsListSection controller={controller} />
                <WorkforceAgentDetailSection controller={controller} />
              </>
            )}

            {confirmation && (
              <ConfirmDialog
                open
                title={
                  confirmation.kind === 'retire'
                    ? `Retire ${confirmation.agent.displayName}?`
                    : `Replace ${confirmation.agent.displayName}?`
                }
                confirmLabel={
                  confirmation.kind === 'retire'
                    ? 'Retire agent'
                    : 'Replace agent'
                }
                danger
                busy={busy}
                onCancel={() => {
                  if (!busy) {
                    setConfirmation(null);
                  }
                }}
                onConfirm={() => {
                  const target = confirmation;
                  setConfirmation(null);
                  if (target.kind === 'retire') {
                    void transitionAgent(target.agent, 'retire');
                  } else {
                    void replaceAgentWithSuccessor(
                      target.agent,
                      target.successorId,
                    );
                  }
                }}
              >
                {confirmation.kind === 'retire' ? (
                  <p>
                    Retiring {confirmation.agent.displayName} closes the agent
                    workforce lifecycle. Existing bindings and assignments stay
                    as history.
                  </p>
                ) : (
                  <p>
                    Replacing {confirmation.agent.displayName} retires it and
                    records {confirmation.successorName} as the successor.
                  </p>
                )}
              </ConfirmDialog>
            )}
          </>
        )}
    </section>
  );
}

export default WorkforceAgentsPage;
