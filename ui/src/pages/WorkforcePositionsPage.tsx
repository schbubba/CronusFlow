import { useParams } from 'react-router-dom';
import {
  ErrorNotice,
  LoadingState,
  PermissionDenied,
} from '../components/shared/Feedback';
import { ConfirmDialog } from '../components/shared/ConfirmDialog';
import { PageHeader } from '../components/shared/PageHeader';
import {
  useOrganizationForPage,
  WorkforceSectionNav,
} from '../components/workforce/shared';
import { useWorkforcePositionsData } from './workforcePositions/useWorkforcePositionsData';
import {
  useWorkforcePositionsActions,
  type WorkforcePositionsModel,
} from './workforcePositions/useWorkforcePositionsActions';
import { WorkforcePositionsJobDefinitionsSection } from './workforcePositions/WorkforcePositionsJobDefinitionsSection';
import { WorkforcePositionsListingsSections } from './workforcePositions/WorkforcePositionsListingsSections';
import { WorkforcePositionsDetailSection } from './workforcePositions/WorkforcePositionsDetailSection';
import { WorkforcePositionsReportingChartSection } from './workforcePositions/WorkforcePositionsReportingChartSection';

export function WorkforcePositionsPage() {
  const { organizationId = '' } = useParams<{ organizationId: string }>();
  const {
    selected: organization,
    loading: organizationLoading,
    loadError: organizationError,
    has,
  } = useOrganizationForPage(organizationId);
  const canRead = has('workforce.read');
  const canManage = has('workforce.manage');
  const data = useWorkforcePositionsData(
    organizationId,
    canRead,
    canManage,
    has,
  );
  const actions = useWorkforcePositionsActions(organizationId, data);
  const model: WorkforcePositionsModel = { ...data, ...actions };
  const {
    notice,
    mutationError,
    loadError,
    loading,
    loadAll,
    closingPosition,
    setClosingPosition,
    positionLabel,
    busy,
    closePosition,
  } = model;

  return (
    <section className="page">
      <PageHeader
        title="Positions"
        description={
          organization
            ? `Job definitions, positions, assignments and reporting chart for ${organization.name}.`
            : 'Job definitions, positions, assignments and reporting chart.'
        }
        back={{ to: '/organizations', label: 'Back to organizations' }}
      />

      {organizationLoading && <LoadingState label="Loading positions…" />}
      {!organizationLoading && organizationError && (
        <ErrorNotice error={organizationError} />
      )}
      {!organizationLoading && !organizationError && organization && !canRead && (
        <PermissionDenied>
          Viewing positions needs workforce.read in this organization.
        </PermissionDenied>
      )}

      {!organizationLoading && !organizationError && organization && canRead && (
        <>
          <WorkforceSectionNav
            organizationId={organizationId}
            current="positions"
          />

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
              retryLabel="Reload positions"
            />
          )}

          {loading ? (
            <LoadingState label="Loading positions…" />
          ) : (
            <>
              <WorkforcePositionsJobDefinitionsSection model={model} />
              <WorkforcePositionsListingsSections model={model} />
              <WorkforcePositionsDetailSection model={model} />
              <WorkforcePositionsReportingChartSection model={model} />
            </>
          )}

          {closingPosition && (
            <ConfirmDialog
              open
              title={`Close ${positionLabel(closingPosition)}?`}
              confirmLabel="Close position"
              danger
              busy={busy}
              onCancel={() => {
                if (!busy) {
                  setClosingPosition(null);
                }
              }}
              onConfirm={() => {
                const target = closingPosition;
                setClosingPosition(null);
                void closePosition(target);
              }}
            >
              <p>
                Closing {positionLabel(closingPosition)} ends the position
                effective today. Existing assignments and reporting history stay
                available.
              </p>
            </ConfirmDialog>
          )}
        </>
      )}
    </section>
  );
}

export default WorkforcePositionsPage;
